using System;
using Flashback;

// 仅测试缓存逻辑。无需 GPU、音频设备或 Windows 媒体编解码器。
internal static class BufferTests
{
    private const long Second = BufferStore.Tick;

    private static void Verify(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
        Console.WriteLine("PASS  " + message);
    }

    private static int Main()
    {
        try
        {
            var settings = new Settings { Seconds = 5, KeySeconds = 2 };
            var buffer = new BufferStore(settings, 640, 360, 1024 * 1024);
            Verify(buffer.Snapshot() == null, "an empty buffer has no clip");
            buffer.Push(0, Second / 2, false, new byte[32]);
            Verify(buffer.Bytes == 0, "discard frames before the first keyframe");
            for (int i = 0; i < 16; i++)
                buffer.Push(i * Second / 2, Second / 2, i % 4 == 0, new byte[32]);
            var clip = buffer.Snapshot();
            Verify(clip != null && clip.Video[0].Key && clip.Video[0].T == 2 * Second,
                   "keep the keyframe preceding the requested start");
            Verify(clip.Duration == 6 * Second && clip.Video.Length == 12,
                   "five requested seconds include one second of keyframe alignment");
            for (int i = 16; i < 30; i++)
                buffer.Push(i * Second / 2, Second / 2, i % 4 == 0, new byte[32]);
            Verify(clip.Video[0].T == 2 * Second && clip.Video.Length == 12,
                   "an earlier snapshot remains available during capture");
            var current = buffer.Snapshot();
            Verify(current.Video[0].T == 10 * Second && current.Duration == 5 * Second,
                   "an exact boundary keeps exactly the requested duration");
            Verify(buffer.Bytes == 10 * 32, "discarded groups release their byte budget");
            buffer.Audio(0, 11 * Second, new float[] { -2, 2 }, 100);
            var audio = buffer.Snapshot().SystemTrack;
            Verify(audio.Length == 1 && audio[0].Pcm[0] == -32768 && audio[0].Pcm[1] == 32767,
                   "saturate loud PCM samples without wraparound");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
