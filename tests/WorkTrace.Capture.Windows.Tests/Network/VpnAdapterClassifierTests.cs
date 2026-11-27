using System.Net.NetworkInformation;
using WorkTrace.Capture.Windows.Networking;

namespace WorkTrace.Capture.Windows.Tests.Networking;

public class VpnAdapterClassifierTests
{
    [Theory]
    [InlineData("Acme VPN", "Acme VPN", NetworkInterfaceType.Ppp)]
    [InlineData("Local Area Connection 2", "Some Tunnel Driver", NetworkInterfaceType.Tunnel)]
    [InlineData("Ethernet 3", "TAP-Windows Adapter V9", NetworkInterfaceType.Ethernet)]
    [InlineData("OpenVPN Wintun", "Wintun Userspace Tunnel", NetworkInterfaceType.Unknown)]
    [InlineData("globex", "WireGuard Tunnel", NetworkInterfaceType.Unknown)]
    [InlineData("OpenVPN Connect DCO Adapter", "OpenVPN Data Channel Offload", NetworkInterfaceType.Ethernet)]
    [InlineData("Ethernet 4", "Fortinet SSL VPN Virtual Ethernet Adapter", NetworkInterfaceType.Ethernet)]
    [InlineData("Ethernet 5", "Cisco AnyConnect Secure Mobility Client Virtual Miniport Adapter for Windows x64", NetworkInterfaceType.Ethernet)]
    [InlineData("Ethernet 6", "Cisco Secure Client Virtual Miniport Adapter", NetworkInterfaceType.Ethernet)]
    [InlineData("Ethernet 7", "PANGP Virtual Ethernet Adapter Secure", NetworkInterfaceType.Ethernet)]
    [InlineData("Ethernet 8", "Check Point Virtual Network Adapter For Endpoint VPN Client", NetworkInterfaceType.Ethernet)]
    [InlineData("Ethernet 9", "SonicWall NetExtender Adapter", NetworkInterfaceType.Ethernet)]
    [InlineData("Ethernet 10", "Juniper Networks Virtual Adapter", NetworkInterfaceType.Ethernet)]
    [InlineData("Ethernet 11", "Ivanti Secure Access Virtual Adapter", NetworkInterfaceType.Ethernet)]
    [InlineData("VPN - VPN Client", "VPN Client Adapter - VPN", NetworkInterfaceType.Ethernet)]
    public void Recognises_vpn_adapters(string name, string description, NetworkInterfaceType type)
    {
        Assert.True(VpnAdapterClassifier.IsVpn(name, description, type));
    }

    [Theory]
    [InlineData("Loopback Pseudo-Interface 1", "Software Loopback Interface 1", NetworkInterfaceType.Loopback)]
    [InlineData("Teredo Tunneling Pseudo-Interface", "Teredo Tunneling Pseudo-Interface", NetworkInterfaceType.Tunnel)]
    [InlineData("isatap.acme.local", "Microsoft ISATAP Adapter", NetworkInterfaceType.Tunnel)]
    [InlineData("vEthernet (Default Switch)", "Hyper-V Virtual Ethernet Adapter", NetworkInterfaceType.Ethernet)]
    [InlineData("vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter #2", NetworkInterfaceType.Ethernet)]
    [InlineData("DockerNAT", "Docker Virtual Adapter", NetworkInterfaceType.Ethernet)]
    [InlineData("VMware Network Adapter VMnet8", "VMware Virtual Ethernet Adapter for VMnet8", NetworkInterfaceType.Ethernet)]
    [InlineData("VirtualBox Host-Only Network", "VirtualBox Host-Only Ethernet Adapter", NetworkInterfaceType.Ethernet)]
    [InlineData("Bluetooth Network Connection", "Bluetooth Device (Personal Area Network)", NetworkInterfaceType.Ethernet)]
    [InlineData("Ethernet", "Intel(R) Ethernet Connection I219-LM", NetworkInterfaceType.Ethernet)]
    [InlineData("Wi-Fi", "Intel(R) Wi-Fi 6 AX201 160MHz", NetworkInterfaceType.Wireless80211)]
    public void Rejects_non_vpn_adapters(string name, string description, NetworkInterfaceType type)
    {
        Assert.False(VpnAdapterClassifier.IsVpn(name, description, type));
    }
}
