using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

public class NetworkInfoViewModelTests
{
    private sealed class FakeNetworkService : IXboxNetworkService
    {
        public string? ConfigJson { get; set; }
        public string? WifiInterfacesJson { get; set; }
        public Dictionary<string, string?> WifiNetworksByGuid { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<string?> GetNetworkConfigAsync() => Task.FromResult(ConfigJson);
        public Task<string?> GetWifiInterfacesAsync() => Task.FromResult(WifiInterfacesJson);
        public Task<string?> GetWifiNetworksAsync(string guid)
            => Task.FromResult(WifiNetworksByGuid.GetValueOrDefault(guid));
    }

    [Fact]
    public async Task Refresh_ParsesAdaptersAndWifiNetworksSortedBySignal()
    {
        var svc = new FakeNetworkService
        {
            ConfigJson = """
                {
                  "Adapters": [
                    {
                      "Description": "Xbox Gigabit Ethernet",
                      "Type": "Ethernet",
                      "HardwareAddress": "AA-BB-CC-DD-EE-FF",
                      "LinkSpeed": "1 Gbps",
                      "IpAddresses": [
                        { "IpAddress": "0.0.0.0", "Mask": "0.0.0.0" },
                        { "IpAddress": "192.168.1.50", "Mask": "255.255.255.0" }
                      ],
                      "Gateways": [
                        { "IpAddress": "0.0.0.0" },
                        { "IpAddress": "192.168.1.1" }
                      ],
                      "DNSAddresses": ["1.1.1.1", "8.8.8.8"],
                      "DHCP": { "Address": { "IpAddress": "192.168.1.1" } }
                    }
                  ]
                }
                """,
            WifiInterfacesJson = """{"Interfaces":[{"GUID":"wifi-guid-1"}]}"""
        };
        svc.WifiNetworksByGuid["wifi-guid-1"] = """
            {
              "AvailableNetworks": [
                { "SSID": "WeakNet", "SignalQuality": 35, "AuthenticationAlgorithm": "WPA2", "AlreadyConnected": false },
                { "SSID": "", "SignalQuality": 99 },
                { "SSID": "Home5G", "SignalQuality": 92, "AuthenticationAlgorithm": "WPA3", "AlreadyConnected": true }
              ]
            }
            """;

        var vm = new NetworkInfoViewModel(svc);
        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.False(vm.IsLoading);
        Assert.Null(vm.StatusMessage);

        var adapter = Assert.Single(vm.Adapters);
        Assert.Equal("Xbox Gigabit Ethernet", adapter.Description);
        Assert.Equal("Ethernet", adapter.TypeName);
        Assert.Equal("AA-BB-CC-DD-EE-FF", adapter.HardwareAddress);
        Assert.Equal("1 Gbps", adapter.LinkSpeed);
        Assert.Equal("192.168.1.50 / 255.255.255.0", adapter.IpAddressesDisplay);
        Assert.Equal("192.168.1.1", adapter.GatewaysDisplay);
        Assert.Equal("1.1.1.1, 8.8.8.8", adapter.DnsDisplay);
        Assert.Equal("192.168.1.1", adapter.DhcpDisplay);

        Assert.Equal(["Home5G", "WeakNet"], vm.WifiNetworks.Select(w => w.Ssid));
        Assert.True(vm.WifiNetworks[0].IsConnected);
        Assert.Equal(92, vm.WifiNetworks[0].SignalQuality);
        Assert.Equal("WPA3", vm.WifiNetworks[0].Authentication);
    }

    [Fact]
    public async Task Refresh_HandlesAlternateWifiSchemasAndMalformedJsonGracefully()
    {
        var svc = new FakeNetworkService
        {
            ConfigJson = "{broken json",
            WifiInterfacesJson = """{"Result":[{"InterfaceGuid":"g2"}]}"""
        };
        svc.WifiNetworksByGuid["g2"] = """
            {
              "Networks": [
                { "ssid": "Guest", "SignalStrength": 60, "Authentication": "Open", "IsConnected": true }
              ]
            }
            """;

        var vm = new NetworkInfoViewModel(svc);
        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Empty(vm.Adapters);
        var wifi = Assert.Single(vm.WifiNetworks);
        Assert.Equal("Guest", wifi.Ssid);
        Assert.Equal(60, wifi.SignalQuality);
        Assert.Equal("Open", wifi.Authentication);
        Assert.True(wifi.IsConnected);
    }
}
