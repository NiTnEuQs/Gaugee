using System.IO;
using System.IO.Pipes;
using System.Text;

namespace Gaugee;

/// <summary>
/// Manettes Flydigi, via le service Windows de Flydigi Space Station : en mode XInput, lui seul peut les interroger.
/// Échange : « FDG_PROTOCOL\n », longueur sur 4 octets, puis message protobuf.
/// </summary>
static class Flydigi
{
    public record Pad(string Name, bool Cable, int Battery);

    const string Header = "FDG_PROTOCOL\n";
    const int MaxLength = 1 << 20;
    static readonly byte[] ListDevices = { 0x08, 0x81, 0x20, 0x1A, 0x00 }; // commande 4097, sans paramètre

    /// <summary>null si le service est absent ou occupé : il n'accepte qu'un client, et l'app Space Station passe avant nous.</summary>
    public static List<Pad>? Read()
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", "fcs.sock", PipeDirection.InOut, PipeOptions.Asynchronous);
            pipe.Connect(300);
            using var timeout = new CancellationTokenSource(1500);
            byte[] request = Encoding.ASCII.GetBytes(Header).Concat(BitConverter.GetBytes(ListDevices.Length)).Concat(ListDevices).ToArray();
            pipe.WriteAsync(request, timeout.Token).AsTask().GetAwaiter().GetResult();
            while (true)
            {
                var head = Receive(pipe, Header.Length + 4, timeout.Token);
                int length = BitConverter.ToInt32(head, Header.Length);
                if (Encoding.ASCII.GetString(head, 0, Header.Length) != Header || length is <= 0 or > MaxLength) return null;
                // Le service peut intercaler une notification avant la réponse attendue.
                if (Parse(Receive(pipe, length, timeout.Token)) is { } pads) return pads;
            }
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException or InvalidDataException)
        {
            return null;
        }
    }

    static byte[] Receive(Stream s, int count, CancellationToken token)
    {
        var buffer = new byte[count];
        for (int read = 0; read < count;)
        {
            int n = s.ReadAsync(buffer.AsMemory(read), token).AsTask().GetAwaiter().GetResult();
            if (n == 0) throw new EndOfStreamException();
            read += n;
        }
        return buffer;
    }

    /// <summary>null si le message n'est pas la liste des appareils.</summary>
    public static List<Pad>? Parse(byte[] message)
    {
        var fields = Fields(message);
        if (!fields.Any(f => f.Id == 1 && f.Value == 4097)) return null;
        return fields.Where(f => f.Id == 5).SelectMany(list => Fields(list.Data)).Where(f => f.Id == 1)
            .Select(f => Fields(f.Data))
            .Where(d => Number(d, 2) == 1) // catégorie manette, et non chargeur ou ventilateur
            .Select(d => new Pad(Encoding.UTF8.GetString(d.FirstOrDefault(f => f.Id == 1).Data ?? Array.Empty<byte>()), Number(d, 3) == 1, Number(d, 9)))
            .ToList();
    }

    static int Number(List<(int Id, ulong Value, byte[] Data)> fields, int id) => (int)fields.FirstOrDefault(f => f.Id == id).Value;

    static List<(int Id, ulong Value, byte[] Data)> Fields(byte[] message)
    {
        var result = new List<(int, ulong, byte[])>();
        int at = 0;
        ulong Varint()
        {
            ulong value = 0;
            for (int shift = 0; shift < 64 && at < message.Length; shift += 7)
            {
                byte b = message[at++];
                value |= (ulong)(b & 0x7F) << shift;
                if (b < 0x80) return value;
            }
            throw new InvalidDataException();
        }
        while (at < message.Length)
        {
            ulong tag = Varint(), value = 0;
            var data = Array.Empty<byte>();
            switch (tag & 7)
            {
                case 0: value = Varint(); break;
                case 2:
                    ulong length = Varint();
                    if (length > (ulong)(message.Length - at)) throw new InvalidDataException();
                    data = message[at..(at += (int)length)];
                    break;
                default: throw new InvalidDataException();
            }
            result.Add(((int)(tag >> 3), value, data));
        }
        return result;
    }

    /// <summary>Le service donne un niveau de 0 à 5, ou 6 pendant la charge (niveau alors inconnu).</summary>
    public static Battery? ToBattery(int level) => level is >= 0 and <= 5 ? new(level * 20, false) : null;
}
