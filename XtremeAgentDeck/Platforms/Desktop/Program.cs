using Uno.UI.Hosting;

namespace XtremeAgentDeck;

internal class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Claude Code runs this program as the deck's hook: pass the call to the host and print its answer, no window.
        if (args.Contains(XtremeAgentDeck.Core.Sessions.ClaudeCode.HookInstaller.Marker))
        {
            var at = Array.IndexOf(args, "--data-dir");
            if (at >= 0 && at + 1 < args.Length)
            {
                XtremeAgentDeck.Core.Settings.AppData.UseFolder(args[at + 1]);
            }

            Environment.Exit(XtremeAgentDeck.Core.Sessions.ClaudeCode.HookClient.RunAsync(
                Console.In, Console.Out, XtremeAgentDeck.Core.Sessions.ClaudeCode.HookEndpointInfo.DefaultPath).GetAwaiter().GetResult());
        }

        // The helper session in Claude Desktop runs this program to wait for the board's requests and to say how each
        // went: no window.
        if (args.Contains(XtremeAgentDeck.Core.Sessions.ClaudeCode.DesktopHelperClient.Marker))
        {
            var at = Array.IndexOf(args, "--data-dir");
            if (at >= 0 && at + 1 < args.Length)
            {
                XtremeAgentDeck.Core.Settings.AppData.UseFolder(args[at + 1]);
            }

            var time = TimeProvider.System;
            Environment.Exit(XtremeAgentDeck.Core.Sessions.ClaudeCode.DesktopHelperClient.RunAsync(
                args, XtremeAgentDeck.Core.Sessions.ClaudeCode.DesktopHelperClient.StandardOutput(), XtremeAgentDeck.Core.Sessions.ClaudeCode.DesktopHelperFiles.ForCurrentUser(time), time, CancellationToken.None).GetAwaiter().GetResult());
        }

        // Before anything else opens: the installer may only want an answer.
        InstalledApp.AnswerInstaller();

        var host = UnoPlatformHostBuilder.Create()
            .App(() => new App())
            .UseX11()
            .UseLinuxFrameBuffer()
            .UseMacOS()
            .UseWin32(b =>
            {
                // The launch right after an update has crashed in some graphics drivers' Vulkan start-up, in another
                // app of ours; that one launch draws with OpenGL.
                if (InstalledApp.WasJustUpdated)
                {
                    b.DisableRenderingBackends(Win32RenderingBackend.Vulkan);
                }
            })
            .Build();

        host.Run();
    }
}
