using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using CoreRCON.PacketFormats;
using CoreRCON.Parsers.Csgo;
using Xunit;

namespace CoreRCON.Tests;

public sealed class LogReceiverUnitTest : IDisposable
{
    private const string Timestamp = "L 08/29/2018 - 16:59:36: ";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    private readonly UdpClient _gameServer = new(new IPEndPoint(IPAddress.Loopback, 0));
    private readonly LogReceiver _receiver;
    private readonly IPEndPoint _receiverEndpoint;

    public LogReceiverUnitTest()
    {
        _receiver = new LogReceiver(0, (IPEndPoint)_gameServer.Client.LocalEndPoint);
        _receiverEndpoint = new IPEndPoint(IPAddress.Loopback, _receiver.ResolvedPort);
    }

    public void Dispose()
    {
        _receiver.Dispose();
        _gameServer.Dispose();
    }

    [Fact]
    public Task ShouldReceiveLogLine() => AssertStillReceivesAsync();

    [Fact]
    public async Task ShouldKeepListeningAfterPacketFromUnknownSender()
    {
        using var stranger = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        await SendAsync(stranger, LogPacket(Timestamp + "spoofed"));

        await AssertStillReceivesAsync();
    }

    public static IEnumerable<object[]> MalformedPackets()
    {
        yield return [Array.Empty<byte>()];
        yield return [new byte[] { 0xFF, 0xFF }];
        yield return [Encoding.ASCII.GetBytes("no source engine header")];
        yield return [LogPacket("too short")];
        yield return [LogPacket("L 99/99/9999 - 99:99:99: impossible date")];
    }

    [Theory]
    [MemberData(nameof(MalformedPackets))]
    public async Task ShouldKeepListeningAfterMalformedPacket(byte[] packet)
    {
        await SendAsync(_gameServer, packet);

        await AssertStillReceivesAsync();
    }

    [Fact]
    public async Task ShouldKeepListeningAfterCallbackThrows()
    {
        _receiver.ListenRaw(body =>
        {
            if (body == "boom")
            {
                throw new InvalidOperationException("Bug in user code");
            }
        });
        await SendAsync(_gameServer, LogPacket(Timestamp + "boom"));

        await AssertStillReceivesAsync();
    }

    [Fact]
    public async Task ShouldKeepListeningAfterParserThrows()
    {
        _receiver.Listen<GameOverScore>(_ => { });
        await SendAsync(_gameServer, LogPacket(Timestamp + "Game Over: competitive mg_active de_cache score 99999999999:0 after 1 min"));

        await AssertStillReceivesAsync();
    }

    [Theory]
    [InlineData('R', "", false)]
    [InlineData('S', "1234", true)]
    public async Task HasPasswordShouldFollowPacketType(char type, string secret, bool expected)
    {
        var received = new TaskCompletionSource<LogAddressPacket>(TaskCreationOptions.RunContinuationsAsynchronously);
        _receiver.ListenPacket(packet => received.TrySetResult(packet));
        await SendAsync(_gameServer, LogPacket(secret + Timestamp + "hello", type));

        Assert.Equal(expected, (await received.Task.WaitAsync(Patience)).HasPassword);
    }

    private async Task AssertStillReceivesAsync()
    {
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _receiver.ListenRaw(body =>
        {
            if (body == "still alive")
            {
                received.TrySetResult();
            }
        });
        await SendAsync(_gameServer, LogPacket(Timestamp + "still alive"));

        Task finished = await Task.WhenAny(received.Task, Task.Delay(Patience));
        Assert.True(finished == received.Task, "LogReceiver stopped receiving");
    }

    private async Task SendAsync(UdpClient sender, byte[] packet)
    {
        await sender.SendAsync(packet, packet.Length, _receiverEndpoint);
        // Let the receiver handle this packet before the test continues
        await Task.Delay(100);
    }

    private static byte[] LogPacket(string line, char type = 'R') =>
        [0xFF, 0xFF, 0xFF, 0xFF, (byte)type, .. Encoding.UTF8.GetBytes(line), (byte)'\n', 0];
}
