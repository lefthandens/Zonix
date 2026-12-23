using System.Runtime.InteropServices;

namespace Zonix.Audio;

/// <summary>Chooses which output device Windows uses for an app.</summary>
public interface IAppRoutingService
{
    /// <summary>The device chosen for this app, or null for System Default.</summary>
    /// <exception cref="AppRoutingException">Windows refused, or this Windows version is not supported.</exception>
    string? GetDevice(uint processId);

    /// <param name="deviceId">Null means System Default.</param>
    /// <exception cref="AppRoutingException">Windows refused, or this Windows version is not supported.</exception>
    void SetDevice(uint processId, string? deviceId);
}

public sealed class AppRoutingException(string message) : Exception(message);

/// <summary>
/// Uses the same hidden Windows feature as Settings > Sound > Volume mixer. Microsoft does not document it,
/// so an update could change it. Everything that depends on it is in this file.
/// Windows does the moving; Zonix never touches the other app's process.
///
/// The interface IDs, method order and device ID format were learned from EarTrumpet
/// (https://github.com/File-New-Project/EarTrumpet). See THIRD-PARTY-NOTICES.txt.
/// </summary>
public sealed class AppRoutingService : IAppRoutingService
{
    private const string FactoryClass = "Windows.Media.Internal.AudioPolicyConfig";
    private const string DevicePrefix = @"\\?\SWD#MMDEVAPI#";
    private const string OutputDeviceSuffix = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";

    // The same methods have a different ID depending on the Windows version.
    private static readonly Guid[] InterfaceIds =
    [
        new("ab3d4648-e242-459f-b02f-541c70306324"), // Windows 11, and Windows 10 21H2 or later
        new("2a59116d-6c4f-45e0-a74f-707e3fef9258"), // Older Windows 10
    ];

    // Position in the interface: 6 standard WinRT methods, then 19 that we don't use.
    private const int SetMethodSlot = 25;
    private const int GetMethodSlot = 26;

    private const int OutputFlow = 0;
    private const int ConsoleRole = 0;
    private const int MultimediaRole = 1;

    private nint _factory;
    private SetEndpoint? _set;
    private GetEndpoint? _get;

    public string? GetDevice(uint processId)
    {
        Connect();
        Check(_get!(_factory, processId, OutputFlow, MultimediaRole, out var text), "read the app's device");
        try
        {
            var buffer = WindowsGetStringRawBuffer(text, out var length);
            var id = Marshal.PtrToStringUni(buffer, (int)length);
            if (id.Length == 0)
                return null;

            if (id.StartsWith(DevicePrefix, StringComparison.OrdinalIgnoreCase))
                id = id[DevicePrefix.Length..];
            if (id.EndsWith(OutputDeviceSuffix, StringComparison.OrdinalIgnoreCase))
                id = id[..^OutputDeviceSuffix.Length];
            return id;
        }
        finally
        {
            WindowsDeleteString(text);
        }
    }

    public void SetDevice(uint processId, string? deviceId)
    {
        Connect();

        nint text = 0;
        if (deviceId is not null)
        {
            var fullId = DevicePrefix + deviceId + OutputDeviceSuffix;
            Check(WindowsCreateString(fullId, (uint)fullId.Length, out text), "prepare the device name");
        }

        try
        {
            Check(_set!(_factory, processId, OutputFlow, MultimediaRole, text), "move the app");
            Check(_set!(_factory, processId, OutputFlow, ConsoleRole, text), "move the app");
        }
        finally
        {
            WindowsDeleteString(text);
        }

        // Windows can say "OK" and still do nothing, so ask what it really saved.
        if (!string.Equals(GetDevice(processId), deviceId, StringComparison.OrdinalIgnoreCase))
            throw new AppRoutingException("Windows accepted the change but did not save it.");
    }

    private void Connect()
    {
        if (_factory != 0)
            return;

        Check(WindowsCreateString(FactoryClass, (uint)FactoryClass.Length, out var className), "start app routing");
        try
        {
            foreach (var interfaceId in InterfaceIds)
            {
                var id = interfaceId;
                if (RoGetActivationFactory(className, ref id, out var factory) != 0 || factory == 0)
                    continue;

                var methods = Marshal.ReadIntPtr(factory);
                _set = GetMethod<SetEndpoint>(methods, SetMethodSlot);
                _get = GetMethod<GetEndpoint>(methods, GetMethodSlot);
                _factory = factory; // Kept until Zonix closes.
                return;
            }
        }
        finally
        {
            WindowsDeleteString(className);
        }

        throw new AppRoutingException("This version of Windows does not offer app routing in a way Zonix knows.");
    }

    private static T GetMethod<T>(nint methods, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(methods, slot * nint.Size));

    private static void Check(int result, string action)
    {
        if (result < 0)
            throw new AppRoutingException($"Windows could not {action} (code 0x{result:X8}).");
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetEndpoint(nint self, uint processId, int flow, int role, nint deviceId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetEndpoint(nint self, uint processId, int flow, int role, out nint deviceId);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(nint className, ref Guid interfaceId, out nint factory);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, uint length, out nint text);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(nint text);

    [DllImport("combase.dll")]
    private static extern nint WindowsGetStringRawBuffer(nint text, out uint length);
}
