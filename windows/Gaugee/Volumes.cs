using System.Runtime.InteropServices;

namespace Gaugee;

record Volume(int Percent, bool Muted);

/// <summary>Volume Windows des sorties audio.</summary>
class Volumes
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class DeviceEnumerator { }

    // Les méthodes _x ne servent qu'à garder l'ordre imposé par Windows.
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDeviceEnumerator
    {
        void _1(); void _2();
        IDevice GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevice
    {
        [return: MarshalAs(UnmanagedType.IUnknown)] object Activate(in Guid type, uint context, IntPtr parameters);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEndpointVolume
    {
        void _1(); void _2(); void _3(); void _4();
        void SetMasterVolumeLevelScalar(float level, IntPtr context);
        void _6();
        float GetMasterVolumeLevelScalar();
        void _8(); void _9(); void _10(); void _11();
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, IntPtr context);
        [return: MarshalAs(UnmanagedType.Bool)] bool GetMute();
    }

    readonly Dictionary<string, IEndpointVolume> endpoints = new();

    public Volume? Read(string output) => Use(output, e => new Volume((int)Math.Round(e.GetMasterVolumeLevelScalar() * 100), e.GetMute()));

    /// <summary>Règle le volume et rétablit le son s'il était coupé, comme le curseur de Windows.</summary>
    public Volume? Set(string output, int percent) => Use(output, e =>
    {
        e.SetMasterVolumeLevelScalar(percent / 100f, IntPtr.Zero);
        e.SetMute(false, IntPtr.Zero);
        return new Volume(percent, false);
    });

    Volume? Use(string output, Func<IEndpointVolume, Volume> action)
    {
        try
        {
            if (!endpoints.TryGetValue(output, out var endpoint))
                endpoints[output] = endpoint = (IEndpointVolume)((IDeviceEnumerator)new DeviceEnumerator()).GetDevice(output).Activate(typeof(IEndpointVolume).GUID, 23, IntPtr.Zero);
            return action(endpoint);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or System.IO.FileNotFoundException or ArgumentException)
        {
            endpoints.Remove(output); // sortie débranchée ou service audio relancé : on repart de zéro au prochain appel
            return null;
        }
    }
}
