namespace Estafet.Scheduler.Plugins.Tests;

public sealed class WebAddressTests
{
    [Theory]
    [InlineData("http://arm-2:50051")]
    [InlineData("https://192.168.1.20:8443/")]
    [InlineData("http://192.168.1.20:80")]
    [InlineData("http://[::1]:50051")]
    public void An_address_with_a_host_and_a_port_is_correct(string address) => Assert.Equal(
        new Uri(address), Assert.IsType<Checked<Uri>.Valid>(WebAddress.Read(address)).Value);

    [Theory]
    [InlineData("")]
    [InlineData("arm-2")]
    [InlineData("arm-2:50051")]
    [InlineData("opc.tcp://arm-2:4840")]
    [InlineData("http://arm-2")]
    [InlineData("http://arm-2:")]
    [InlineData("http://192.168.1.80")]
    [InlineData("http://arm-2:0")]
    [InlineData("http://[::80]")]
    [InlineData("http://arm-2:50051/moves")]
    [InlineData("http://arm-2:50051?speed=1")]
    [InlineData("http://arm-2:50051/#top")]
    [InlineData("http://user:text@arm-2:50051")]
    public void An_other_text_is_refused_and_the_reason_shows_the_correct_form(string address)
    {
        string reason = Assert.IsType<Checked<Uri>.NotValid>(WebAddress.Read(address)).Reason;

        Assert.Equal(
            $"The address \"{address}\" does not have the form http://host:port.", reason);
    }
}
