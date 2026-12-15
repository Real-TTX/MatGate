using System.Globalization;
using Mat.Remote.Contracts.Desk;
using Matgate.Models;
using SkiaSharp;

namespace Matgate.Services;

// The accent of a design against the surfaces of the theme (step 16, "Akzentfarbe"): WCAG contrast of at least 3:1 against the light AND the dark surface (white and #1A1B20, as
// MatDesk checks it). A colour that does not reach it gets a variant for that mode, mixed with black (light) or white (dark) in steps of 2 % until it does.
public static class DeskBrandColours
{
    public const string LightSurface = "#FFFFFF";
    public const string DarkSurface = "#1A1B20";
    public const double MinContrast = 3.0;

    // The colours per mode; null when the value is not "#RRGGBB".
    public static DeskAccentColours? Of(string? accent)
    {
        if (DeskBrandText.Colour(accent) is not { } chosen)
        {
            return null;
        }

        return new DeskAccentColours(chosen, Fit(chosen, LightSurface, toward: 0), Fit(chosen, DarkSurface, toward: 255));
    }

    // The contrast of two colours (1 to 21).
    public static double Contrast(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    // The text on a surface of this colour (a button in the accent): black or white, whichever reads better - like QuickDesk's palette.
    public static string OnAccent(string colour) => Contrast(colour, "#000000") >= Contrast(colour, "#FFFFFF") ? "#000000" : "#FFFFFF";

    private static string Fit(string colour, string surface, int toward)
    {
        if (Contrast(colour, surface) >= MinContrast)
        {
            return colour;
        }

        var (r, g, b) = Rgb(colour);
        for (var step = 1; step <= 50; step++)
        {
            var t = step / 50.0;
            var mixed = Hex(Mix(r, toward, t), Mix(g, toward, t), Mix(b, toward, t));
            if (Contrast(mixed, surface) >= MinContrast)
            {
                return mixed;
            }
        }

        return toward == 0 ? "#000000" : "#FFFFFF";
    }

    private static int Mix(int channel, int toward, double t) => (int)Math.Round(channel * (1 - t) + toward * t, MidpointRounding.AwayFromZero);

    private static double Luminance(string colour)
    {
        var (r, g, b) = Rgb(colour);
        return (0.2126 * Linear(r)) + (0.7152 * Linear(g)) + (0.0722 * Linear(b));
    }

    private static double Linear(int channel)
    {
        var c = channel / 255.0;
        return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    private static (int R, int G, int B) Rgb(string colour) =>
        (int.Parse(colour.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
         int.Parse(colour.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
         int.Parse(colour.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));

    private static string Hex(int r, int g, int b) => string.Create(CultureInfo.InvariantCulture, $"#{r:X2}{g:X2}{b:X2}");
}

// A logo made by the server: the PNG - or why the upload was refused (German, English).
public sealed record DeskLogoResult(byte[]? Png, string? German, string? English)
{
    public static DeskLogoResult Refused(string german, string english) => new(null, german, english);
}

// The logo of a design (step 16): the upload is never kept or served - the server decodes it (PNG or JPEG only, SkiaSharp) and draws it anew, fitted and centred into a transparent
// square PNG of DeskBrandLimits.LogoSize pixels, at most DeskBrandLimits.LogoMaxBytes. Nothing of the file survives but its pixels (no metadata, no text chunk). SVG is refused:
// there is no renderer without scripts and outside references here.
public static class DeskLogoImages
{
    // What an upload may be at most.
    public const int MaxUploadBytes = 5 * 1024 * 1024;

    // What a picture may have at most (a small file can unpack to a huge picture).
    public const long MaxPixels = 40_000_000;

    public static DeskLogoResult Make(byte[] upload, string? fileName = null, string? contentType = null)
    {
        if (upload.Length == 0)
        {
            return DeskLogoResult.Refused("Die Datei ist leer.", "The file is empty.");
        }

        if (upload.Length > MaxUploadBytes)
        {
            return DeskLogoResult.Refused("Das Logo ist zu groß (höchstens 5 MB).", "The logo is too big (5 MB at most).");
        }

        if (LooksLikeSvg(upload, fileName, contentType))
        {
            return DeskLogoResult.Refused("SVG geht nicht – bitte ein PNG oder JPEG hochladen.", "SVG is not possible - please upload a PNG or JPEG.");
        }

        using var data = SKData.CreateCopy(upload);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg))
        {
            return DeskLogoResult.Refused("Nur PNG oder JPEG.", "PNG or JPEG only.");
        }

        var (width, height) = (codec.Info.Width, codec.Info.Height);
        if (width < 1 || height < 1 || (long)width * height > MaxPixels)
        {
            return DeskLogoResult.Refused("Das Bild hat zu viele Pixel.", "The picture has too many pixels.");
        }

        using var source = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var decoded = codec.GetPixels(source.Info, source.GetPixels());
        if (decoded is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            return DeskLogoResult.Refused("Nur PNG oder JPEG.", "PNG or JPEG only.");
        }

        var size = DeskBrandLimits.LogoSize;
        var scale = Math.Min((float)size / width, (float)size / height);
        var (w, h) = (Math.Max(1f, width * scale), Math.Max(1f, height * scale));
        var target = SKRect.Create((size - w) / 2f, (size - h) / 2f, w, h);

        using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        using (var image = SKImage.FromBitmap(source))
        {
            surface.Canvas.DrawImage(image, target, new SKSamplingOptions(SKCubicResampler.Mitchell));
        }

        using var snapshot = surface.Snapshot();
        using var encoded = snapshot.Encode(SKEncodedImageFormat.Png, 100);
        var png = encoded.ToArray();
        return png.Length > DeskBrandLimits.LogoMaxBytes
            ? DeskLogoResult.Refused("Das Logo wird als PNG zu groß (höchstens 200 KB).", "The logo becomes too big as a PNG (200 KB at most).")
            : new DeskLogoResult(png, null, null);
    }

    // An SVG (or any XML) by its name, its type or its first characters.
    private static bool LooksLikeSvg(byte[] upload, string? fileName, string? contentType)
    {
        var name = fileName ?? "";
        if (name.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".svgz", StringComparison.OrdinalIgnoreCase)
            || (contentType ?? "").Contains("svg", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var start = System.Text.Encoding.UTF8.GetString(upload, 0, Math.Min(upload.Length, 512)).TrimStart('﻿', ' ', '\t', '\r', '\n');
        return start.StartsWith('<');
    }
}
