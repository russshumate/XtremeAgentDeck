namespace XtremeAgentDeck.Core.Remote;

/// <summary>What the host does for one companion once it is let in, however it connected: the board, details and commands.</summary>
internal static class CompanionService
{
    /// <summary>Answers a companion until it leaves. <paramref name="close"/> ends the connection when sending the board fails;
    /// <paramref name="quit"/> closes the Hub, for those who may.</summary>
    public static async Task RunAsync(HostEngine engine, DeviceRef device, SecureChannel channel, Func<Task> close, CancellationToken ct, Action? quit = null)
    {
        Task? pump = null;
        while (await channel.ReceiveAsync(ct) is { } bytes)
        {
            switch (ProtocolCodec.DecodeCompanion(bytes))
            {
                case Subscribe subscribe when pump is null:
                    pump = Task.Run(async () =>
                    {
                        await foreach (var update in engine.WatchAsync(device, subscribe.SinceVersion, ct))
                        {
                            await SendAsync(update);
                        }
                    }, ct);

                    // A pump that fails closes the connection, so the companion reconnects rather than wait forever.
                    _ = pump.ContinueWith(_ => close(), TaskContinuationOptions.OnlyOnFaulted);
                    break;

                case DetailsRequest request:
                    var details = await engine.GetDetailsAsync(device, request.SessionId, ct);
                    await SendAsync(new DetailsReply(request.RequestId, details is null ? null : DetailsData.From(details)));
                    break;

                case HistoryRequest request:
                    var history = await engine.GetHistoryAsync(device, request.From, ct);
                    await SendAsync(new HistoryReply(request.RequestId, history));
                    break;

                case QuitHub when quit is not null:
                    quit();
                    break;

                case CommandRequest request:
                    var result = await engine.ExecuteAsync(device, request.Command, ct);
                    await SendAsync(engine.For(device, new CommandReply(request.RequestId, result)));
                    break;
            }
        }

        ValueTask SendAsync(HostMessage message) => channel.SendAsync(ProtocolCodec.Encode(message), ct);
    }
}
