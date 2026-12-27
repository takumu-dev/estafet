namespace Estafet.Scheduler.Plugins.Tests;

public sealed class HostAddressTests
{
    [Theory]
    [InlineData("opc.tcp://cnc-1:4840")]
    [InlineData("opc.tcp://192.168.1.20:4840/")]
    [InlineData("opc.tcp://[::1]:4840")]
    public void An_address_with_the_scheme_a_host_and_a_port_is_correct(string address) =>
        Assert.Equal(
            new Uri(address),
            Assert.IsType<Checked<Uri>.Valid>(HostAddress.Read(address, "opc.tcp")).Value);

    [Theory]
    [InlineData("")]
    [InlineData("cnc-1:4840")]
    [InlineData("http://cnc-1:4840")]
    [InlineData("opc.tcp://cnc-1")]
    [InlineData("opc.tcp://:4840")]
    [InlineData("opc.tcp://cnc-1:0")]
    [InlineData("opc.tcp://cnc-1:4840/server")]
    [InlineData("opc.tcp://cnc-1:4840?a=1")]
    [InlineData("opc.tcp://user:text@cnc-1:4840")]
    public void An_other_text_is_refused_and_the_reason_shows_the_correct_form(string address)
    {
        Checked<Uri> result = HostAddress.Read(address, "opc.tcp");

        Assert.Equal(
            $"The address \"{address}\" does not have the form opc.tcp://host:port.",
            Assert.IsType<Checked<Uri>.NotValid>(result).Reason);
    }
}
