// Round trip of the Metal library through the C API Matgate uses (Mat.Remote.Screen/Video/Pyrowave.cs):
// NV12 in, encode, packetize, push, decode_cpu_buffer_synchronous to YUV420P, PSNR of the luma.
// Built and run by pyrowave-native.yml on macOS and by hand on a Mac (see README.md):
//   clang -O2 metal-roundtrip.c -o metal-roundtrip && ./metal-roundtrip ./libpyrowave.dylib
#include <dlfcn.h>
#include <math.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

typedef struct { void *device; int width, height, chroma; } create_info;
typedef struct { void *data[3]; size_t stride[3]; size_t size[3]; int width, height, format; } cpu_buffer;
typedef struct { size_t max; } rate_control;
typedef struct { size_t offset, size; } packet;

static double now_ms(void) { struct timespec t; clock_gettime(CLOCK_MONOTONIC, &t); return t.tv_sec * 1e3 + t.tv_nsec / 1e6; }

int main(int argc, char **argv)
{
	const char *path = argc > 1 ? argv[1] : "./libpyrowave.dylib";
	void *lib = dlopen(path, RTLD_NOW | RTLD_LOCAL);
	if (!lib) { printf("dlopen: %s\n", dlerror()); return 2; }
#define F(name, ...) __typeof__(__VA_ARGS__) name = (__typeof__(__VA_ARGS__))dlsym(lib, #name); if (!name) { printf("missing %s\n", #name); return 2; }
	F(pyrowave_get_api_version, void (*)(uint32_t *, uint32_t *, uint32_t *));
	F(pyrowave_create_default_device, int (*)(void **));
	F(pyrowave_encoder_create, int (*)(create_info *, void **));
	F(pyrowave_encoder_encode_cpu, int (*)(void *, cpu_buffer *, rate_control *));
	F(pyrowave_encoder_compute_num_packets, int (*)(void *, size_t, size_t *));
	F(pyrowave_encoder_packetize, int (*)(void *, packet *, size_t, size_t *, void *, size_t));
	F(pyrowave_encoder_destroy, void (*)(void *));
	F(pyrowave_decoder_create, int (*)(create_info *, void **));
	F(pyrowave_decoder_clear, void (*)(void *));
	F(pyrowave_decoder_push_packet, int (*)(void *, const void *, size_t));
	F(pyrowave_decoder_decode_is_ready, bool (*)(void *, bool));
	F(pyrowave_decoder_decode_cpu_buffer_synchronous, int (*)(void *, cpu_buffer *));
	F(pyrowave_decoder_destroy, void (*)(void *));

	uint32_t major, minor, patch;
	pyrowave_get_api_version(&major, &minor, &patch);
	printf("api %u.%u.%u\n", major, minor, patch);

	void *device = NULL;
	int r = pyrowave_create_default_device(&device);
	if (r) { printf("device: %d\n", r); return 1; }

	const int w = 1920, h = 1080;
	create_info info = { device, w, h, 0 };
	void *enc = NULL, *dec = NULL;
	if ((r = pyrowave_encoder_create(&info, &enc))) { printf("encoder: %d\n", r); return 1; }
	if ((r = pyrowave_decoder_create(&info, &dec))) { printf("decoder: %d\n", r); return 1; }

	uint8_t *nv12 = malloc((size_t)w * h * 3 / 2);
	uint8_t *y = malloc((size_t)w * h), *u = malloc((size_t)w * h / 4), *v = malloc((size_t)w * h / 4);
	uint8_t *bits = malloc(8u << 20);
	packet *packets = malloc(sizeof(packet) * 65536);
	double worst = 1e9, enc_ms = 0, dec_ms = 0;
	const int frames = 30;
	for (int f = 0; f < frames; f++)
	{
		for (int j = 0; j < h; j++)
			for (int i = 0; i < w; i++)
				nv12[(size_t)j * w + i] = (uint8_t)((i + j + f * 7) & 0xff) / 2 + (((i / 64) + (j / 64)) & 1) * 64 + 16;
		for (size_t k = 0; k < (size_t)w * h / 2; k++)
			nv12[(size_t)w * h + k] = (uint8_t)(128 + ((k * 3 + f) % 64) - 32);

		cpu_buffer in = { { nv12, nv12 + (size_t)w * h, NULL }, { w, w, 0 }, { (size_t)w * h, (size_t)w * h / 2, 0 }, w, h, 0 };
		rate_control rc = { 4u << 20 };
		double t0 = now_ms();
		if ((r = pyrowave_encoder_encode_cpu(enc, &in, &rc))) { printf("encode: %d\n", r); return 1; }
		size_t count = 0, written = 0;
		if ((r = pyrowave_encoder_compute_num_packets(enc, 64 * 1024, &count))) { printf("count: %d\n", r); return 1; }
		if ((r = pyrowave_encoder_packetize(enc, packets, 64 * 1024, &written, bits, 8u << 20))) { printf("packetize: %d\n", r); return 1; }
		double t1 = now_ms();
		size_t total = 0;
		for (size_t p = 0; p < written; p++)
		{
			if ((r = pyrowave_decoder_push_packet(dec, bits + packets[p].offset, packets[p].size))) { printf("push: %d\n", r); return 1; }
			total += packets[p].size;
		}
		if (!pyrowave_decoder_decode_is_ready(dec, false)) { printf("not ready\n"); return 1; }
		cpu_buffer out = { { y, u, v }, { w, w / 2, w / 2 }, { (size_t)w * h, (size_t)w * h / 4, (size_t)w * h / 4 }, w, h, 1 };
		if ((r = pyrowave_decoder_decode_cpu_buffer_synchronous(dec, &out))) { printf("decode: %d\n", r); return 1; }
		double t2 = now_ms();
		double se = 0;
		for (size_t k = 0; k < (size_t)w * h; k++) { double d = (double)y[k] - nv12[k]; se += d * d; }
		double psnr = 10 * log10(255.0 * 255.0 / (se / ((double)w * h) + 1e-9));
		double cse = 0;
		for (size_t k = 0; k < (size_t)w * h / 4; k++) { double d = (double)u[k] - nv12[(size_t)w * h + 2 * k]; cse += d * d; }
		double cpsnr = 10 * log10(255.0 * 255.0 / (cse / ((double)w * h / 4) + 1e-9));
		if (psnr < worst) worst = psnr;
		if (f > 0) { enc_ms += t1 - t0; dec_ms += t2 - t1; }
		if (f < 2 || f == frames - 1)
			printf("frame %d: %zu packets, %zu bytes, luma psnr %.1f dB, cb psnr %.1f dB, encode %.1f ms, decode %.1f ms\n", f, written, total, psnr, cpsnr, t1 - t0, t2 - t1);
	}
	printf("worst luma psnr %.1f dB, mean encode %.2f ms, mean decode %.2f ms\n", worst, enc_ms / (frames - 1), dec_ms / (frames - 1));

	// Damaged input must be refused or decoded, never crash.
	pyrowave_decoder_clear(dec);
	memset(bits, 0xA5, 4096);
	int bad = pyrowave_decoder_push_packet(dec, bits, 4096);
	printf("garbage packet -> %d\n", bad);

	pyrowave_decoder_destroy(dec);
	pyrowave_encoder_destroy(enc);
	return worst >= 38 ? 0 : 1;
}
