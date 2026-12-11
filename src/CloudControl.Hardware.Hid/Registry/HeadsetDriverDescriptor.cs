using CloudControl.Core.Capabilities;
using CloudControl.Core.Interfaces;

namespace CloudControl.Hardware.Hid.Registry;

/// <summary>
/// Metadata and factory descriptor for a supported USB HID headset model.
/// </summary>
public sealed record HeadsetDriverDescriptor(
    ushort VendorId,
    ushort ProductId,
    string ModelName,
    HeadsetCapabilities Capabilities,
    Func<IHeadsetDriver> Factory);
