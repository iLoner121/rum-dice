using System.Net;
using RumDice.Core;
using Xunit;

namespace RumDice.Tests;

public sealed class PlatformErrorTests {
    [Theory]
    [InlineData(4006, true)]
    [InlineData(4014, true)]
    [InlineData(1001, false)]
    public void CloseCodesArePlatformSpecific(int code, bool fatal) {
        var qq = new QQBot.Net.WebSocketClosedException(code, "secret");
        var kook = new Kook.Net.WebSocketClosedException(code, "secret");
        Assert.Equal((fatal, $"QQ WebSocket {code}"), QQClientConnector.ClassifyError(new Exception("wrapped", qq)));
        Assert.Equal((false, $"KOOK WebSocket {code}"), KookClientConnector.ClassifyError(kook));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, true)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    public void HttpErrorsExposeOnlyStatusAndPlatformCodes(HttpStatusCode status, bool fatal) {
        var qq = new QQBot.Net.HttpException(status, InterfaceStub.Create<QQBot.Net.IRequest>((_, _) => null),
            null, "secret", 42, "trace");
        var kook = new Kook.Net.HttpException(status, InterfaceStub.Create<Kook.Net.IRequest>((_, _) => null),
            null, "secret", []);
        foreach (var result in new[] { QQClientConnector.ClassifyError(qq), KookClientConnector.ClassifyError(kook) }) {
            Assert.Equal(fatal, result.Fatal);
            Assert.StartsWith($"HTTP {(int)status} ", result.Description);
            Assert.DoesNotContain("secret", result.Description);
            Assert.DoesNotContain("trace", result.Description);
        }
    }

    [Theory]
    [InlineData("Processing SelfUser failed")]
    [InlineData("Processing Guilds failed")]
    public void InitializationFailuresRemainFatal(string message) {
        var error = new Exception(message, new InvalidOperationException("secret"));
        Assert.Equal((true, "InvalidOperationException"), QQClientConnector.ClassifyError(error));
        Assert.Equal((true, "InvalidOperationException"), KookClientConnector.ClassifyError(error));
    }
}
