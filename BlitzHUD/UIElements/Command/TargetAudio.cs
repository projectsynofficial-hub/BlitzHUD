using System.Runtime.InteropServices;
using System.Buffers.Binary;
using System.Threading;

namespace KingdomHeartsPlugin.UIElements.Command;

// Dedicated single-channel worker: no audio I/O or waits in the draw callback.
// Latest request wins. Uses the Windows default output without changing device volume.
internal sealed class TargetAudio : IDisposable
{
    private sealed record Clip(byte[] Samples, uint Rate);
    private sealed record Request(Clip Clip, float Volume);
    private readonly Clip acquire, release;
    private readonly object gate = new();
    private readonly AutoResetEvent signal = new(false);
    private readonly Thread worker;
    private Request? pending;
    private bool stopping, driverFault;
    private string error = "";
    public string Error => Volatile.Read(ref error);

    public TargetAudio(string directory)
    {
        acquire = Read(Path.Combine(directory, "acquire.wav"));
        release = Read(Path.Combine(directory, "release.wav"));
        worker = new Thread(Work) { IsBackground = true, Name = "BlitzHUD target audio" };
        worker.Start();
    }
    public void Play(bool select, float volume)
    {
        lock (gate)
        {
            if (stopping) return;
            pending = volume > 0 ? new Request(select ? acquire : release, Math.Clamp(volume, 0, 1) * (select ? 1f : 2.4f)) : null;
            signal.Set();
        }
    }
    public void Cancel()
    {
        lock (gate) { if (!stopping) { pending = null; signal.Set(); } }
    }
    public void Dispose()
    {
        lock (gate) { if (stopping) return; stopping = true; pending = null; signal.Set(); }
        // Driver operations are isolated from the UI. Worker owns the event and native buffers.
        worker.Join(1000);
    }
    private void Work()
    {
        try
        {
            signal.WaitOne();
            while (true)
            {
                Request? request;
                lock (gate) { if (stopping) break; request = pending; pending = null; signal.Reset(); }
                if (request != null && !driverFault)
                {
                    try { Volatile.Write(ref error, ""); Output(request); }
                    catch (Exception ex) { Volatile.Write(ref error, ex.Message); }
                }
                // A new request or cancel can interrupt Output; do not lose that wakeup.
                lock (gate) { if (stopping) break; if (pending != null) continue; }
                signal.WaitOne();
            }
        }
        finally { signal.Dispose(); }
    }
    private static Clip Read(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        if (reader.ReadUInt32() != 0x46464952) throw new InvalidDataException("Not RIFF: " + path);
        reader.ReadUInt32();
        if (reader.ReadUInt32() != 0x45564157) throw new InvalidDataException("Not WAVE: " + path);
        uint rate = 0; byte[]? data = null;
        while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
        {
            uint id = reader.ReadUInt32(); int size = checked((int)reader.ReadUInt32());
            long next = reader.BaseStream.Position + size + (size & 1);
            if (next > reader.BaseStream.Length + 1) throw new InvalidDataException("Invalid WAV chunk");
            if (id == 0x20746d66 && size >= 16)
            {
                ushort format = reader.ReadUInt16(), channels = reader.ReadUInt16();
                rate = reader.ReadUInt32(); reader.ReadUInt32(); reader.ReadUInt16();
                ushort bits = reader.ReadUInt16();
                if (format != 1 || channels != 1 || bits != 16) throw new InvalidDataException("Expected mono 16-bit PCM");
            }
            else if (id == 0x61746164) data = reader.ReadBytes(size);
            reader.BaseStream.Position = next;
        }
        if (rate < 8000 || rate > 192000 || data == null || data.Length == 0 || data.Length % 2 != 0)
            throw new InvalidDataException("Invalid PCM data: " + path);
        return new Clip(data, rate);
    }
    private void Output(Request req)
    {
        if (signal.WaitOne(0)) return;
        byte[] samples = (byte[])req.Clip.Samples.Clone();
        for (int i = 0; i < samples.Length; i += 2)
        {
            var sample = BinaryPrimitives.ReadInt16LittleEndian(samples.AsSpan(i, 2));
            BinaryPrimitives.WriteInt16LittleEndian(samples.AsSpan(i, 2), (short)Math.Clamp(Math.Round(sample * req.Volume), short.MinValue, short.MaxValue));
        }
        var fmt = new WaveFormat { FormatTag = 1, Channels = 1, SamplesPerSec = req.Clip.Rate,
            AvgBytesPerSec = req.Clip.Rate * 2, BlockAlign = 2, BitsPerSample = 16 };
        Check(waveOutOpen(out var device, uint.MaxValue, ref fmt, IntPtr.Zero, IntPtr.Zero, 0), "open");
        IntPtr buffer = IntPtr.Zero, header = IntPtr.Zero;
        uint headerSize = (uint)Marshal.SizeOf<WaveHeader>();
        bool prepared = false;
        try
        {
            buffer = Marshal.AllocHGlobal(samples.Length); Marshal.Copy(samples, 0, buffer, samples.Length);
            header = Marshal.AllocHGlobal((int)headerSize);
            Marshal.StructureToPtr(new WaveHeader { Data = buffer, BufferLength = (uint)samples.Length }, header, false);
            Check(waveOutPrepareHeader(device, header, headerSize), "prepare"); prepared = true;
            Check(waveOutWrite(device, header, headerSize), "write");
            // New events interrupt this clip; no overlapping chirps or stale FIFO.
            var deadline = Environment.TickCount64 + 1500;
            while ((Marshal.PtrToStructure<WaveHeader>(header).Flags & 1) == 0 && Environment.TickCount64 < deadline)
                if (signal.WaitOne(10)) break;
        }
        finally
        {
            if (prepared)
            {
                waveOutReset(device);
                uint result = waveOutUnprepareHeader(device, header, headerSize);
                // Never free memory while a driver still owns it. Retry on STILLPLAYING.
                for (int i = 0; result == 33 && i < 100; i++)
                { Thread.Sleep(10); result = waveOutUnprepareHeader(device, header, headerSize); }
                if (result != 0)
                {
                    // Fail safe: retain the outstanding buffers/device rather than risk use-after-free.
                    driverFault = true;
                    Volatile.Write(ref error, "Audio driver did not release its buffer (" + result + "). Audio disabled until reload.");
                    buffer = header = IntPtr.Zero;
                    device = IntPtr.Zero;
                }
            }
            if (device != IntPtr.Zero) waveOutClose(device);
            if (header != IntPtr.Zero) Marshal.FreeHGlobal(header);
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
        }
    }
    private static void Check(uint code, string operation)
    { if (code != 0) throw new InvalidOperationException($"Target audio {operation}: Windows audio error {code}"); }
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort FormatTag, Channels;
        public uint SamplesPerSec, AvgBytesPerSec;
        public ushort BlockAlign, BitsPerSample, ExtraSize;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public IntPtr Data;
        public uint BufferLength, BytesRecorded;
        public UIntPtr User;
        public uint Flags, Loops;
        public IntPtr Next;
        public UIntPtr Reserved;
    }
    [DllImport("winmm.dll")] private static extern uint waveOutOpen(out IntPtr handle, uint deviceId, ref WaveFormat format, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] private static extern uint waveOutPrepareHeader(IntPtr handle, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveOutWrite(IntPtr handle, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveOutReset(IntPtr handle);
    [DllImport("winmm.dll")] private static extern uint waveOutUnprepareHeader(IntPtr handle, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveOutClose(IntPtr handle);
}
