using System.Net;
using Microsoft.AspNetCore.Http;
using OnePieceMap.Api.Resilience;

namespace OnePieceMap.Tests.Unit;

public class ClientIpTests
{
    [Theory]
    [InlineData("198.51.100.7", "198.51.100.7")]
    [InlineData("::ffff:198.51.100.7", "198.51.100.7")]
    [InlineData("2001:db8:1:1:aaaa:bbbb:cccc:dddd", "2001:db8:1:1::/64")]
    [InlineData("fe80::1%3", "fe80::/64")]
    [InlineData(null, "unknown")]
    public void GetClientIp_WithoutAHeader_GoesByTheConnection(string? remote, string expected)
        => Assert.Equal(expected, GetClientIp(remote, new ProxyOptions(), "203.0.113.9"));

    [Theory]
    [InlineData("203.0.113.9", "203.0.113.9")]
    [InlineData(" 203.0.113.9 ", "203.0.113.9")]
    [InlineData("::ffff:203.0.113.9", "203.0.113.9")]
    [InlineData("2001:db8:2:2::9", "2001:db8:2:2::/64")]
    [InlineData("not-an-ip", "198.51.100.7")]
    [InlineData("203.0.113.9, 203.0.113.10", "198.51.100.7")]
    [InlineData("", "198.51.100.7")]
    [InlineData(null, "198.51.100.7")]
    public void GetClientIp_WithAHeader_GoesByItWhenItIsAnAddress(string? header, string expected)
        => Assert.Equal(expected, GetClientIp("198.51.100.7", new ProxyOptions { ClientIpHeader = "X-Real-IP" }, header));

    [Fact]
    public void GetClientIp_WhenTheProxyIsNotTrusted_IgnoresTheHeader()
    {
        var options = new ProxyOptions { TrustForwardedHeaders = false, ClientIpHeader = "X-Real-IP" };

        Assert.Equal("198.51.100.7", GetClientIp("198.51.100.7", options, "203.0.113.9"));
    }

    private static string GetClientIp(string? remote, ProxyOptions options, string? realIp)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = remote is null ? null : IPAddress.Parse(remote);
        if (realIp is not null)
        {
            context.Request.Headers["X-Real-IP"] = realIp;
        }

        return ResilienceExtensions.GetClientIp(context, options);
    }
}
