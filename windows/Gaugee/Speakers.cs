using System.Runtime.InteropServices;

namespace Gaugee;

/// <summary>Son anti-veille : force en %, et aigu (19 kHz) ou grave (20 Hz).</summary>
record struct Signal(int Level, bool High);

/// <summary>Garde-fou anti-veille : joue en boucle un son inaudible sur les sorties choisies.</summary>
class Speakers
{
    // Beaucoup d'enceintes s'endorment sans signal, même si un flux muet est ouvert : il faut un vrai son.
    // L'oreille est presque sourde à ces deux fréquences. L'aigu sert aux petites enceintes, qui ignorent les sons très graves.
    // La force est réglable : une table de mixage baissée l'affaiblit aussi.
    const int Rate = 48000, Low = 20, High = 19000;

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct Format { public ushort Tag, Channels; public uint Rate, BytesPerSecond; public ushort Block, Bits, Extra; }
    [StructLayout(LayoutKind.Sequential)]
    struct Header { public IntPtr Data; public int Length, Recorded; public IntPtr User; public uint Flags, Loops; public IntPtr Next, Reserved; }
    [StructLayout(LayoutKind.Sequential)]
    struct Time { public uint Type, Value, Extra; }

    [DllImport("winmm")] static extern uint waveOutGetNumDevs();
    [DllImport("winmm")] static extern uint waveOutMessage(IntPtr device, uint message, out int size, IntPtr unused);
    [DllImport("winmm", CharSet = CharSet.Unicode)] static extern uint waveOutMessage(IntPtr device, uint message, [Out] char[] id, IntPtr size);
    [DllImport("winmm")] static extern uint waveOutOpen(out IntPtr handle, uint device, in Format format, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm")] static extern uint waveOutPrepareHeader(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm")] static extern uint waveOutUnprepareHeader(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm")] static extern uint waveOutWrite(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm")] static extern uint waveOutGetPosition(IntPtr handle, ref Time time, int size);
    [DllImport("winmm")] static extern uint waveOutReset(IntPtr handle);
    [DllImport("winmm")] static extern uint waveOutClose(IntPtr handle);

    static readonly int HeaderSize = Marshal.SizeOf<Header>();

    record Stream(IntPtr Handle, IntPtr Header) { public Signal Signal; public uint Position; public long CheckedAt = Environment.TickCount64; }
    readonly Dictionary<string, Stream> streams = new();

    /// <summary>Aligne les sons joués sur la liste voulue ; renvoie les sorties où c'est impossible.</summary>
    public List<string> Apply(IReadOnlyDictionary<string, Signal> outputs)
    {
        lock (streams)
        {
            // Un flux se fige après une mise en veille du PC ou quand une app prend la sortie pour elle seule : on le relance.
            foreach (var (id, stream) in streams.ToList())
            {
                bool stalled = Stalled(stream);
                if (!stalled && outputs.TryGetValue(id, out var signal)) { Change(stream, signal); continue; }
                if (!stalled) Fade(stream, 0);
                Stop(stream);
                streams.Remove(id);
            }

            var failed = new List<string>();
            foreach (var (id, signal) in outputs.Where(o => !streams.ContainsKey(o.Key)))
                if (Start(id) is { } stream) Change(streams[id] = stream, signal); else failed.Add(id);
            return failed;
        }
    }

    static void Change(Stream s, Signal wanted)
    {
        if (s.Signal.High != wanted.High)
        {
            Fade(s, 0);
            s.Signal = new(0, wanted.High);
        }
        Fade(s, wanted.Level);
    }

    // Windows relit le tampon à chaque boucle : on le modifie en place, par petits pas, pour éviter un « ploc ».
    static void Fade(Stream s, int level)
    {
        var (from, high) = s.Signal;
        if (from == level) return;
        const int steps = 20;
        for (int i = 1; i <= steps; i++)
        {
            var sound = Tone(from + (level - from) * i / (double)steps, high);
            Marshal.Copy(sound, 0, s.Header + HeaderSize, sound.Length);
            Thread.Sleep(30);
        }
        s.Signal = new(level, high);
        if (level == 0) Thread.Sleep(200); // laisse sortir ce que Windows avait déjà lu
    }

    static bool Stalled(Stream s)
    {
        if (Environment.TickCount64 - s.CheckedAt < 2000) return false;
        var time = new Time { Type = 4 }; // TIME_BYTES
        if (waveOutGetPosition(s.Handle, ref time, Marshal.SizeOf<Time>()) != 0 || time.Value == s.Position) return true;
        (s.Position, s.CheckedAt) = (time.Value, Environment.TickCount64);
        return false;
    }

    static Stream? Start(string output)
    {
        uint count = waveOutGetNumDevs(), device = 0;
        while (device < count && !string.Equals(OutputId(device), output, StringComparison.OrdinalIgnoreCase)) device++;
        var format = new Format { Tag = 1, Channels = 2, Rate = Rate, BytesPerSecond = Rate * 4, Block = 4, Bits = 16 };
        if (device == count || waveOutOpen(out var handle, device, format, IntPtr.Zero, IntPtr.Zero, 0) != 0) return null;

        var sound = Tone(0, false);
        var memory = Marshal.AllocHGlobal(HeaderSize + sound.Length * 2);
        Marshal.Copy(sound, 0, memory + HeaderSize, sound.Length);
        var header = new Header { Data = memory + HeaderSize, Length = sound.Length * 2 };
        Marshal.StructureToPtr(header, memory, false);
        var stream = new Stream(handle, memory);
        if (waveOutPrepareHeader(handle, memory, HeaderSize) == 0)
        {
            header = Marshal.PtrToStructure<Header>(memory);
            (header.Flags, header.Loops) = (header.Flags | 4 | 8, uint.MaxValue); // début et fin de boucle, sans limite utile
            Marshal.StructureToPtr(header, memory, false);
            if (waveOutWrite(handle, memory, HeaderSize) == 0) return stream;
        }
        Stop(stream);
        return null;
    }

    static void Stop(Stream s)
    {
        waveOutReset(s.Handle);
        // Tant que Windows garde le tampon, libérer sa mémoire ferait planter l'app.
        if (waveOutUnprepareHeader(s.Handle, s.Header, HeaderSize) == 0) Marshal.FreeHGlobal(s.Header);
        waveOutClose(s.Handle);
    }

    static string? OutputId(uint device)
    {
        const uint idMessage = 0x811, sizeMessage = 0x812; // DRV_QUERYFUNCTIONINSTANCEID(SIZE)
        if (waveOutMessage((IntPtr)device, sizeMessage, out int size, IntPtr.Zero) != 0) return null;
        var id = new char[size / 2];
        return waveOutMessage((IntPtr)device, idMessage, id, (IntPtr)size) == 0 ? new string(id).TrimEnd('\0') : null;
    }

    /// <summary>Une seconde de stéréo 16 bits : un nombre entier de périodes, donc une boucle sans clic.</summary>
    public static short[] Tone(double level, bool high)
    {
        var samples = new short[Rate * 2];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (short)(Math.Sin(2 * Math.PI * (high ? High : Low) * (i / 2) / Rate) * level / 100 * short.MaxValue);
        return samples;
    }
}
