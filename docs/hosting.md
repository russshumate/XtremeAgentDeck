# Hosting the web companion

The app runs in a browser too (WebAssembly). There are two ways to use it there:

1. **The live demo**: the app as its own host, with the made-up sample sessions, tickets and messages, so anyone can try the board without installing anything. It is built with `-p:WebDemo=true` and served from GitHub Pages.
2. **A real companion**: the same app, built without `WebDemo`, paired with your own desktop, showing your real board.

## The live demo on GitHub Pages

`.github/workflows/pages.yml` builds the demo on every push to `main` (so a broken build shows at once) and publishes it to GitHub Pages only when the repository variable `DEPLOY_PAGES` is `true`.

To turn it on, once:

1. **Settings > Pages > Build and deployment > Source: GitHub Actions.**
2. **Settings > Secrets and variables > Actions > Variables > New repository variable**: `DEPLOY_PAGES` = `true`.
3. **Actions > Web demo (GitHub Pages) > Run workflow** (or push to `main`).

The demo is then at `https://russshumate.github.io/XtremeAgentDeck/`. The README links there.

What the demo is:

- Everything runs in the visitor's browser. There is no server behind it and nothing is sent anywhere: the sessions, feed items, approvals and digest are the same made-up ones as `--sample-sessions` on the desktop.
- A line under the board's title says it is a demo with made-up sessions.
- Settings and the board's state live in memory and reset on reload.
- It doesn't depend on the relay: it is a host of its own, with no desktop to reach.

## A real web companion, and the relay

A web companion that shows your own desktop's board connects to that desktop. From a browser, that needs the relay:

- A page served over HTTPS (as GitHub Pages is) may only open secure WebSocket connections (`wss://`). The host's own address on your network is plain `ws://`, so a hosted page can't reach it directly; it has to go through a relay that has a TLS certificate.
- Which relay host to use (and so its address) is still open: see the relay tickets (the relay service, and the end-to-end test from another network). Until that is decided, the hosted build is the demo only.

When the relay is up, a second Pages site (or a path under the same one) can serve the companion build without `WebDemo`; it pairs through the relay address shown in the host's pairing code, exactly like a phone.

## Serving it somewhere else

Any static web server works. Publish, then serve `out/wwwroot`:

```shell
dotnet publish XtremeAgentDeck/XtremeAgentDeck.csproj -c Release -f net10.0-browserwasm -p:AppTargets=net10.0-browserwasm -p:WebDemo=true -o out
```

Add `-p:WasmShellWebAppBasePath=./` when it is served from a sub-folder rather than the root of the site. The server must send `.wasm` files as `application/wasm`.
