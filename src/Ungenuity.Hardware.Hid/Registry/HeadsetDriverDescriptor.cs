using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;

namespace Ungenuity.Hardware.Hid.Registry;

/// <summary>
/// Metadata and factory descriptor for a supported USB HID headset model.
/// </summary>
public sealed record HeadsetDriverDescriptor(
    ushort VendorId,
    ushort ProductId,
    string ModelName,
    HeadsetCapabilities Capabilities,
    Func<IHeadsetDriver> Factory,
    int Priority = 100);
