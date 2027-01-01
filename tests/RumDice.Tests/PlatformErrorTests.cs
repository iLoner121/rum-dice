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

    [Fact]
    public void SdkRateLimitedExceptionsAreNotMisclassifiedAsUnknownTimeouts() {
        var qqRate = new QQBot.Net.RateLimitedException(InterfaceStub.Create<QQBot.Net.IRequest>((_, _) => null));
        var kookRate = new Kook.Net.RateLimitedException(InterfaceStub.Create<Kook.Net.IRequest>((_, _) => null));
        Assert.Equal((false, "QQ 请求触发限流"), QQClientConnector.ClassifyError(qqRate));
        Assert.Equal((false, "KOOK 请求触发限流"), KookClientConnector.ClassifyError(kookRate));
    }

    [Fact]
    public void HttpSendClassificationSeparatesRateLimitRejectionTransientAndUnknown() {
        var qqReq = InterfaceStub.Create<QQBot.Net.IRequest>((_, _) => null);
        var kookReq = InterfaceStub.Create<Kook.Net.IRequest>((_, _) => null);

        var qq429 = new QQBot.Net.HttpException(HttpStatusCode.OK, qqReq, QQBot.QQBotErrorCode.ChannelHitWriteRateLimit, "secret");
        Assert.Equal(RumDice.Framework.SendStatusType.RateLimited, QQClientConnector.ClassifyHttpSendException(qq429, true).Status);

        var qqReject = new QQBot.Net.HttpException(HttpStatusCode.OK, qqReq, QQBot.QQBotErrorCode.SendMessageError, "secret", 40034106, "trace");
        var qqRejectResult = QQClientConnector.ClassifyHttpSendException(qqReject, true);
        Assert.Equal(RumDice.Framework.SendStatusType.Rejected, qqRejectResult.Status);
        Assert.DoesNotContain("secret", qqRejectResult.Reason);
        Assert.DoesNotContain("trace", qqRejectResult.Reason);

        var kook200Err = new Kook.Net.HttpException(HttpStatusCode.OK, kookReq, Kook.KookErrorCode.GeneralError, "secret", []);
        Assert.Equal(RumDice.Framework.SendStatusType.Rejected, KookClientConnector.ClassifyHttpSendException(kook200Err, false).Status);

        var kook503 = new Kook.Net.HttpException(HttpStatusCode.ServiceUnavailable, kookReq, null, "secret", []);
        Assert.Equal(RumDice.Framework.SendStatusType.TransientFailure, KookClientConnector.ClassifyHttpSendException(kook503, false).Status);
        Assert.Equal(RumDice.Framework.SendStatusType.Unknown, KookClientConnector.ClassifyHttpSendException(kook503, true).Status);
    }
}
