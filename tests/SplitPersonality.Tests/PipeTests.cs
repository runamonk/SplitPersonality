using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text;

namespace SplitPersonality.Tests;

[SupportedOSPlatform("windows")]
public class PipeTests
{
    // The pipe a copy run as administrator listens on: made by hand, so check it takes a message.
    [Fact]
    public async Task TheElevatedPipeTakesAMessage()
    {
        var name = "SplitPersonalityTest-" + Guid.NewGuid().ToString("N");
        using var server = Program.ElevatedPipe(name);
        var waiting = server.WaitForConnectionAsync(TestContext.Current.CancellationToken);
        using (var client = new NamedPipeClientStream(".", name, PipeDirection.Out))
        {
            await client.ConnectAsync(2000, TestContext.Current.CancellationToken);
            await client.WriteAsync(Encoding.UTF8.GetBytes(@"C:\Temp"), TestContext.Current.CancellationToken);
        }
        await waiting;
        using var reader = new StreamReader(server, Encoding.UTF8);
        Assert.Equal(@"C:\Temp", await reader.ReadToEndAsync(TestContext.Current.CancellationToken));
    }
}
