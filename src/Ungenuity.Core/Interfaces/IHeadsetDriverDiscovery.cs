namespace Ungenuity.Core.Interfaces;

public interface IHeadsetDriverDiscovery
{
    IHeadsetDriver? DiscoverPreferredDriver();
}
