using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using Amberline.AirCompanion;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Amberline.Tests.Air;

public static partial class AirPlayerInstallChecks
{
    [Check("server.air-player-shortcut-slow-host", TimeoutSeconds = 120)]
    public static void TheStartWaitsForAHostWhoseAnswerTakesMoreThanASecond() => SlowHostAsync().GetAwaiter().GetResult();

    /// <summary>
    /// Batch 956: a Linux player's start said "The remote AIR platform did not become ready within 20s", twice, with nothing else in its
    /// log. A friend's start waits for the host's <c>/health</c> through its own proxy (Program.WaitForHealthAsync), and the proxy fetches
    /// that answer from the host over the pinned HTTPS port. Here the host answers after 1.5 s, as a new TLS connection plus a round trip
    /// to a distant host can take under Wine: the start must still find the host ready. Every port is a free one of this check's own. The
    /// client version the host names is the line's own (Program.ExpectedAirClientIdentity), so the check runs on both lines.
    /// </summary>
    private static async Task SlowHostAsync()
    {
        var client = (string)typeof(Amberline.AirCompanion.Program).GetField("ExpectedAirClientIdentity", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        using var certificate = AirRemoteChecks.CreateCertificate();
        var remotePort = AirRemoteChecks.FreePort();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, remotePort, listen => listen.UseHttps(certificate)));
        await using var app = builder.Build();
        app.MapGet("/health", async () =>
        {
            await Task.Delay(1500);
            return Results.Json(new { status = "ready", service = "Amberline.AirPlatform", protocol = 1, client });
        });
        await app.StartAsync();
        try
        {
            var invitation = new AirRemoteInvitation("127.0.0.1", remotePort, "", certificate.GetCertHashString(HashAlgorithmName.SHA256),
                ChatPort: AirRemoteChecks.FreePort());
            await using var proxy = await AirRemoteProxy.StartWithPortsAsync(invitation, AirRemoteChecks.FreePort(), AirRemoteChecks.FreePort(),
                AirRemoteChecks.FreePort());
            var health = new Uri($"http://127.0.0.1:{proxy.HttpPort}/health");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var answer = await Amberline.AirCompanion.Program.WaitForHealthAsync(health, CancellationToken.None);
            TestAssert.True(answer is null && clock.Elapsed < TimeSpan.FromSeconds(5),
                $"the start gave up on, or kept waiting for, a host that answers ready after 1.5 s (answer {answer}, {clock.Elapsed.TotalSeconds:0.0} s)");
        }
        finally { await app.StopAsync(); }

        // When it still cannot start, the dialog says what happened and what to do, and its details what the last check got: no answer, or
        // the proxy's 502 (it could not reach the host), is the usual "Cannot reach"; any other answer is the host's own.
        foreach (var (answer, happened, detail) in new[] { (0, "Cannot reach Alpha.", "(no answer)"), (502, "Cannot reach Alpha.", "HTTP 502"),
                     (429, "Alpha could not start.", "HTTP 429"), (200, "Alpha could not start.", "HTTP 200, not ready") })
        {
            var problem = PlayerMode.StartProblem(Amberline.AirCompanion.Program.RemoteNotReady(answer), "Alpha", "127.0.0.1", "shortcut.log");
            TestAssert.Equal(happened, problem.WhatHappened);
            TestAssert.True(problem.WhatToDo.Contains("Try again", StringComparison.Ordinal) && problem.Details.Contains(detail, StringComparison.Ordinal),
                problem.Report());
        }
    }
}
