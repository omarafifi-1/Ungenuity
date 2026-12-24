namespace Ungenuity.Core.Capabilities;

[Flags]
public enum HeadsetCapabilities
{
    None = 0,
    SidetoneToggle = 1 << 0,
    SidetoneLevel = 1 << 1,
    BatteryStatus = 1 << 2,
    AutoPowerOff = 1 << 3,
    HardwareEq = 1 << 4,
    VoicePrompts = 1 << 5,
    HardwareMicMuteEvents = 1 << 6,
    Experimental = 1 << 7,
    BoomMicDetection = 1 << 8,
    HardwareSidetoneStatus = 1 << 9,
    HardwareSurroundStatus = 1 << 10,
}
