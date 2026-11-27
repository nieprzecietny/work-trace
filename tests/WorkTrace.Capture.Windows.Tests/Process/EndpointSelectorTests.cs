using System.Net;
using WorkTrace.Capture.Windows.Processes;

namespace WorkTrace.Capture.Windows.Tests.Processes;

public class EndpointSelectorTests
{
    private static (IPAddress, int) E(string ip, int port) => (IPAddress.Parse(ip), port);

    [Fact]
    public void Prefers_the_protocol_port()
    {
        var selected = EndpointSelector.Select([E("192.0.2.10", 443), E("192.0.2.20", 3389)], 3389);

        Assert.Equal(("192.0.2.20", 3389), selected);
    }

    [Fact]
    public void Falls_back_to_other_ports_such_as_a_gateway()
    {
        var selected = EndpointSelector.Select([E("198.51.100.7", 8443), E("198.51.100.5", 443)], 3389);

        Assert.Equal(("198.51.100.5", 443), selected);
    }

    [Fact]
    public void Ignores_loopback_and_unspecified()
    {
        Assert.Null(EndpointSelector.Select([E("127.0.0.1", 22), E("::1", 22), E("0.0.0.0", 22), E("192.0.2.1", 0)], 22));
    }

    [Fact]
    public void Maps_v4_in_v6_and_prefers_ipv4()
    {
        var selected = EndpointSelector.Select([E("2001:db8::5", 22), E("::ffff:10.20.30.40", 22)], 22);

        Assert.Equal(("10.20.30.40", 22), selected);
    }

    [Fact]
    public void Choice_is_stable_regardless_of_order()
    {
        var a = EndpointSelector.Select([E("10.0.0.2", 22), E("10.0.0.1", 22)], 22);
        var b = EndpointSelector.Select([E("10.0.0.1", 22), E("10.0.0.2", 22)], 22);

        Assert.Equal(a, b);
    }

    [Fact]
    public void Empty_input_gives_null()
    {
        Assert.Null(EndpointSelector.Select([], 22));
    }
}
