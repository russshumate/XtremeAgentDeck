# The relay

Companions on the host's own network connect to it directly. From anywhere else (a laptop on another Wi-Fi, a phone
on mobile data) they go through a relay: a small server that the host and its companions both connect **out** to, so
nothing on the desktop is opened to the internet.

The relay can't read anything. Every message is sealed end to end between the host and the paired device before it
leaves either of them, so the relay only ever sees ciphertext. It stores nothing and logs no content.

## How it works

1. The host keeps a control line open to `/host/{hostId}`. Its id is made from its public key, and it proves it holds
   the matching private key before the relay accepts it, so nobody else can take its place.
2. A companion connects to `/to/{hostId}`. The relay tells the host on its control line; the host opens
   `/accept/{connectionId}`; the relay joins the two connections and passes frames both ways.
3. The companion and the host then run their encrypted handshake through it, exactly as on a direct link.

## Running one

```
dotnet run --project XtremeAgentDeck.Relay -- --port 8080
```

It listens on `--port`, or the `PORT` environment variable, or 8080. `--local` listens on this computer only, for
trying it out. Put it behind a proxy that terminates TLS, so companions use `wss://`.

On the host, put the relay's address (such as `wss://relay.example.com/`) in Settings > Devices. The pairing code then
lists the relay address as well, and paired devices use it when the host's own address can't be reached.
