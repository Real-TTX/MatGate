using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Matgate.Agent.Unix.Screen;

// ScreenCaptureKit (macOS 12.3 and later) without a compiler for Objective-C: its answers come as blocks, its pictures and
// sounds to an object that says it is an SCStreamOutput. Both are made here - a block is a small structure with a C function in
// it, the class is put together at run time. MacScreenStream takes the picture with it, MacSound the sound.
internal static unsafe class MacScreenKit
{
    public const int ScreenOutput = 0;
    public const int AudioOutput = 1;

    private static readonly ConcurrentDictionary<nint, TaskCompletionSource<(nint Content, nint Error)>> Waiting = new();
    private static readonly ConcurrentDictionary<nint, Receiver> Outputs = new();
    private static readonly object ClassGate = new();
    private static nint _outputClass;
    private static long _asked;

    // Who gets what a stream delivers (on the stream's own queue), and hears when macOS ended it.
    public interface Receiver
    {
        void Take(nint sample, int type);

        void Stopped(string why);
    }

    // macOS said nothing in time: for a stream that starts, mostly because it is asking the person at the Mac.
    public sealed class NoAnswerException() : InvalidOperationException("ScreenCaptureKit did not answer.");

    public static bool IsAvailable => NativeLibrary.TryLoad(Mac.ScreenCaptureKit, out _) && Mac.objc_getClass("SCStream") != 0;

    // A filter for one whole display (the main one when `display` is not there); to be released.
    // `wait`: a display that was only just made may not be in the list yet.
    public static nint Filter(uint display, bool wait = false)
    {
        for (var tries = 0; wait && tries < 10; tries++)
        {
            if (Find(display, exactly: true) is not 0 and var there)
            {
                return there;
            }

            Thread.Sleep(100);
        }

        return Find(display, exactly: false);
    }

    private static nint Find(uint display, bool exactly)
    {
        var content = Ask("getShareableContentWithCompletionHandler:", Mac.objc_getClass("SCShareableContent"), withContent: true, TimeSpan.FromSeconds(10));
        try
        {
            var displays = Mac.Call(content, "displays");
            var count = displays == 0 ? 0 : (long)Mac.Call(displays, "count");
            nint found = 0;
            for (var index = 0; index < count; index++)
            {
                var one = Mac.Call(displays, "objectAtIndex:", index);
                if ((index == 0 && !exactly) || (uint)Mac.Call(one, "displayID") == display)
                {
                    found = one;
                }
            }

            return found == 0 && exactly ? 0 : found == 0
                ? throw new InvalidOperationException("ScreenCaptureKit names no display.")
                : Mac.Send(Mac.Call(Mac.objc_getClass("SCContentFilter"), "alloc"), Mac.sel_registerName("initWithDisplay:excludingWindows:"), found, Mac.Call(Mac.objc_getClass("NSArray"), "array"));
        }
        finally
        {
            Mac.Call(content, "release");
        }
    }

    // The object a stream hands its samples to.
    public static nint Output(Receiver receiver)
    {
        var output = Mac.Call(OutputClass(), "new");
        Outputs[output] = receiver;
        return output;
    }

    public static void Forget(nint output)
    {
        Outputs.TryRemove(output, out _);
        Mac.Call(output, "release");
    }

    // Sends `selector` with a block as its last argument (after `first`, when there is one) and waits for the block to be called.
    // `withContent`: it hands over an object (returned, retained) and an error, otherwise only an error. The block is of the kind the compiler makes for one that uses
    // nothing around it, with a number behind it that says whose answer it is: an answer that comes too late reaches nobody.
    public static nint Ask(string selector, nint receiver, bool withContent, TimeSpan patience, nint first = 0)
    {
        var id = (nint)Interlocked.Increment(ref _asked);
        var answer = new TaskCompletionSource<(nint Content, nint Error)>(TaskCreationOptions.RunContinuationsAsynchronously);
        Waiting[id] = answer;
        var block = withContent
            ? Block((nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&OnAnswer, "v24@?0@8@16", id)
            : Block((nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OnDone, "v16@?0@8", id);
        if (first != 0)
        {
            Mac.Send(receiver, Mac.sel_registerName(selector), first, block);
        }
        else
        {
            Mac.Call(receiver, selector, block);
        }

        if (!answer.Task.Wait(patience) && Waiting.TryRemove(id, out _))
        {
            throw new NoAnswerException();
        }

        var (content, error) = answer.Task.GetAwaiter().GetResult();
        if (error != 0)
        {
            var text = Mac.ErrorText(error);
            Mac.Call(error, "release");
            if (content != 0)
            {
                Mac.Call(content, "release");
            }

            throw new InvalidOperationException("ScreenCaptureKit: " + text);
        }

        return withContent && content == 0 ? throw new InvalidOperationException("ScreenCaptureKit gave nothing to record.") : content;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnAnswer(nint block, nint content, nint error) => Said(block, content, error);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnDone(nint block, nint error) => Said(block, 0, error);

    private static void Said(nint block, nint content, nint error)
    {
        if (Waiting.TryRemove(((Literal*)block)->Id, out var answer))
        {
            // Kept beyond the block: whatever it hands over is gone when it returns.
            answer.TrySetResult((content == 0 ? 0 : Mac.Call(content, "retain"), error == 0 ? 0 : Mac.Call(error, "retain")));
        }
    }

    private static nint OutputClass()
    {
        lock (ClassGate)
        {
            if (_outputClass != 0)
            {
                return _outputClass;
            }

            var type = Mac.objc_allocateClassPair(Mac.objc_getClass("NSObject"), "MatgateStreamOutput", 0);
            if (type == 0)
            {
                throw new InvalidOperationException("The Objective-C runtime made no class for the stream.");
            }

            Mac.class_addMethod(type, Mac.sel_registerName("stream:didOutputSampleBuffer:ofType:"),
                (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, nint, nint, void>)&OnSample, "v@:@^{opaqueCMSampleBuffer=}q");
            Mac.class_addMethod(type, Mac.sel_registerName("stream:didStopWithError:"),
                (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, nint, void>)&OnStopped, "v@:@@");
            foreach (var name in new[] { "SCStreamOutput", "SCStreamDelegate" })
            {
                if (Mac.objc_getProtocol(name) is var protocol and not 0)
                {
                    Mac.class_addProtocol(type, protocol);
                }
            }

            Mac.objc_registerClassPair(type);
            return _outputClass = type;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSample(nint self, nint selector, nint stream, nint sample, nint type)
    {
        if (sample == 0 || !Outputs.TryGetValue(self, out var receiver))
        {
            return;
        }

        try
        {
            receiver.Take(sample, (int)type);
        }
        catch (Exception exception)
        {
            // Nothing may leave a function macOS called.
            AgentLog.WriteLimited("screen-kit", "Screen stream: " + exception.Message);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnStopped(nint self, nint selector, nint stream, nint error)
    {
        try
        {
            if (Outputs.TryGetValue(self, out var receiver))
            {
                receiver.Stopped(error == 0 ? "ended" : Mac.ErrorText(error));
            }
        }
        catch (Exception exception)
        {
            AgentLog.WriteLimited("screen-kit", "Screen stream: " + exception.Message);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Literal
    {
        public nint Isa;
        public int Flags;
        public int Reserved;
        public nint Invoke;
        public nint Descriptor;
        public nint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Descriptor
    {
        public nuint Reserved;
        public nuint Size;
        public nint Signature;
    }

    // Never copied and never freed (macOS may call it late): some hundred bytes for each question, a few in a session.
    private static nint Block(nint invoke, string signature, nint id)
    {
        var isa = Mac.Address(Mac.LibSystem, "_NSConcreteGlobalBlock");
        if (isa == 0)
        {
            throw new InvalidOperationException("macOS has no blocks to hand to ScreenCaptureKit.");
        }

        var descriptor = (Descriptor*)NativeMemory.AllocZeroed((nuint)sizeof(Descriptor));
        descriptor->Size = (nuint)sizeof(Literal);
        descriptor->Signature = Marshal.StringToCoTaskMemUTF8(signature);
        var literal = (Literal*)NativeMemory.AllocZeroed((nuint)sizeof(Literal));
        literal->Isa = isa;
        literal->Flags = (1 << 28) | (1 << 30); // global, with a signature
        literal->Invoke = invoke;
        literal->Descriptor = (nint)descriptor;
        literal->Id = id;
        return (nint)literal;
    }
}
