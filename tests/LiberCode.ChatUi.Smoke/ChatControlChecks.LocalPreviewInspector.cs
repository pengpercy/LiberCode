using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void LocalPreviewInspector()
    {
        var syntheticOwner = new PreviewTerminalOwner(1, 1);
        var boundChoices = typeof(MainWindowViewModel).GetMethod("ProjectLocalPreviewChoices", BindingFlags.Static | BindingFlags.NonPublic)!;
        var mergedPorts = Enumerable.Range(30_000, 40).Reverse().Select((port, index) =>
        {
            var proof = (LocalPreviewPort)Activator.CreateInstance(typeof(LocalPreviewPort),
                BindingFlags.Instance | BindingFlags.NonPublic, binder: null,
                args: [syntheticOwner, syntheticOwner, "/synthetic", System.Net.IPAddress.Loopback, port, (ulong)port],
                culture: null)!;
            return new InspectorLocalPortRow(index < 20 ? "Terminal A" : "Terminal B", proof.Url, proof);
        }).ToArray();
        var duplicate = mergedPorts[^1] with { Terminal = "Duplicate terminal" };
        var bounded = (InspectorLocalPortRow[])boundChoices.Invoke(null, [mergedPorts.Append(duplicate)])!;
        Require(bounded.Select(row => row.Proof.Port).SequenceEqual(Enumerable.Range(30_000, 32)) &&
            ReferenceEquals(bounded[0], mergedPorts[^1]),
            "the native port chooser merges terminal rows, deduplicates and limits the combined sorted result to 32");

        T3NativeInspectorTabLifecycle();
        T3NativePreviewTabState();
        if (!OperatingSystem.IsLinux() || !LocalPreviewPorts.IsSupported || !File.Exists("/usr/bin/python3")) return;
        var folder = Directory.CreateTempSubdirectory("libercode-preview-inspector-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var root = folder.FullName;
            var server = Path.Combine(root, "fixture.py");
            File.WriteAllText(server, """
                import http.server
                import pathlib
                import struct
                import zlib

                def chunk(kind, body):
                    data = kind + body
                    return struct.pack(">I", len(body)) + data + struct.pack(">I", zlib.crc32(data))
                pixel = (b"\x89PNG\r\n\x1a\n" +
                    chunk(b"IHDR", struct.pack(">IIBBBBB", 1, 1, 8, 6, 0, 0, 0)) +
                    chunk(b"IDAT", zlib.compress(b"\x00\xff\x00\x00\xff")) + chunk(b"IEND", b""))

                class Handler(http.server.BaseHTTPRequestHandler):
                    def log_message(self, *args):
                        pass
                    def do_GET(self):
                        with open("requests", "a") as log:
                            log.write(self.path + "\n")
                        if self.path == "/pdf":
                            body = b"%PDF-1.7 example"
                            content = "application/pdf"
                        elif self.path == "/broken":
                            body = b"not a raster image"
                            content = "image/png"
                        elif self.path == "/image":
                            body = pixel
                            content = "image/png"
                        else:
                            body = (b'<meta data-if="a<b>c" name="viewport"><style>theme-marker</style>'
                                b'<h1>Preview fixture</h1><script>blocked()</script>'
                                b'<template><template>hidden-inner</template>hidden-outer</template>'
                                b'<img src="/never-request.png"><p data-sample="x > attribute-only">Static content</p>')
                            content = "text/html"
                        self.send_response(200)
                        self.send_header("Content-Type", content)
                        self.send_header("Content-Length", str(len(body)))
                        self.end_headers()
                        self.wfile.write(body)

                with http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler) as endpoint:
                    endpoint.timeout = 0.05
                    pathlib.Path("ready").write_text(str(endpoint.server_port))
                    while not pathlib.Path("stop").exists():
                        endpoint.handle_request()
                """);
            var engine = new InMemoryOrchestrationEngine();
            workspace = new MainWindowViewModel(engine);
            Require(AddLocalProjectFixture(workspace, root) is null, "the disposable local project is selected");
            var project = workspace.DraftProject;
            Require(project?.Location == root, "live fixture checkout is selected");
            workspace.ToggleTerminalCommand.Execute(null);
            var serverStart = workspace.RunInTerminalAsync("/usr/bin/python3 " + "'" + server + "'");
            var ready = Path.Combine(root, "ready");
            Wait(() => serverStart.IsCompleted && File.Exists(ready) && File.ReadAllText(ready).Length > 0,
                "the actual runtime terminal starts its loopback-only fixture");
            serverStart.GetAwaiter().GetResult();
            var port = int.Parse(File.ReadAllText(ready), System.Globalization.CultureInfo.InvariantCulture);
            var inspector = new RightPanelTabs { DataContext = workspace };
            window = new Window { Width = 650, Height = 610, Content = inspector };
            window.Show();
            workspace.SelectInspectorTabCommand.Execute("Preview");
            Pump(100);
            ClickVisible(inspector.FindControl<Button>("DiscoverLocalPreviewButton")!);
            Wait(() => workspace.LocalPreviewPorts.Any(row => row.Proof.Port == port), "actual Find Local Ports discovers terminal-owned child");
            var requestFile = Path.Combine(root, "requests");
            Require(!File.Exists(requestFile), "discovery never dials the port");
            var portEntry = inspector.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Name == "OpenLocalPreviewPortButton" && button.DataContext is InspectorLocalPortRow row && row.Proof.Port == port);
            ClickVisible(portEntry);
            Wait(() => workspace.LocalPreviewText.Contains("Static content", StringComparison.Ordinal),
                "actual preview port button renders the bounded local response");
            Require(workspace.LocalPreviewText == "Preview fixture\n\nStatic content" &&
                File.ReadAllLines(requestFile).SequenceEqual(["/"]), "native snapshot omits scripts, CSS, nested template and quoted attribute contents without requesting resources");

            var typedAddress = inspector.FindControl<TextBox>("InspectorPreviewAddress")!;
            var addressStatus = inspector.FindControl<TextBlock>("InspectorPreviewAddressStatus")!;
            var validate = inspector.FindControl<Button>("ValidateInspectorPreviewAddressButton")!;
            typedAddress.Text = $"//127.0.0.1:{port}/private-token?token=fixture-secret#internal";
            Pump(80);
            ClickVisible(validate);
            Require(workspace.DisplayedPreviewAddress == $"http://127.0.0.1:{port}/private-token?token=fixture-secret#internal" &&
                addressStatus.Text?.Contains($"http://127.0.0.1:{port}", StringComparison.Ordinal) == true &&
                !addressStatus.Text.Contains("fixture-secret", StringComparison.Ordinal) &&
                !addressStatus.Text.Contains("private-token", StringComparison.Ordinal) &&
                !addressStatus.Text.Contains("#internal", StringComparison.Ordinal), "address bar interprets without echoing sensitive URL parts into status");
            ClickVisible(inspector.FindControl<Button>("LoadTypedLocalPreviewButton")!);
            Require(File.ReadAllLines(requestFile).SequenceEqual(["/"]) && workspace.LocalPreviewFeedback.Length > 0,
                "display-only syntax cannot load even an already verified endpoint");
            typedAddress.Text = "localhost:3000 is not responding";
            Pump(80);
            ClickVisible(validate);
            Require(!addressStatus.Text!.Contains("not responding", StringComparison.Ordinal) &&
                File.ReadAllLines(requestFile).SequenceEqual(["/"]), "free text is not echoed or sent to a search service");
            workspace.PreviewAddress = $"localhost:{port}/pdf";
            Require(workspace.LocalPreviewText.Length == 0 && workspace.LocalPreviewImage is null,
                "editing the address immediately drops the previous snapshot");
            Require(File.ReadAllLines(requestFile).SequenceEqual(["/"]), "address editing does not fetch");
            ClickVisible(inspector.FindControl<Button>("LoadTypedLocalPreviewButton")!);
            Wait(() => File.ReadAllLines(requestFile).Contains("/pdf") && !workspace.LocalPreviewBusy, "explicit load checks typed path");
            Require(workspace.LocalPreviewText.Length == 0 && workspace.LocalPreviewFeedback.Length > 0,
                "network PDF is rejected, not handed to the file PDF opener");
            workspace.PreviewAddress = $"localhost:{port}/broken";
            ClickVisible(inspector.FindControl<Button>("LoadTypedLocalPreviewButton")!);
            Wait(() => File.ReadAllLines(requestFile).Contains("/broken") && !workspace.LocalPreviewBusy, "damaged image reply processed");
            Require(workspace.LocalPreviewImage is null && workspace.LocalPreviewFeedback.Length > 0,
                "damaged image has an error instead of falling back to arbitrary document text");
            workspace.PreviewAddress = $"127.0.0.1:{port}/image";
            ClickVisible(inspector.FindControl<Button>("LoadTypedLocalPreviewButton")!);
            Wait(() => workspace.LocalPreviewImage is not null, "bounded PNG is decoded through the actual preview surface");
            Require(workspace.LocalPreviewImage!.PixelSize.Width == 1, "preview renders the fixture pixel");
            ClickVisible(portEntry);
            Wait(() => workspace.LocalPreviewText.Contains("Static content", StringComparison.Ordinal), "owned endpoint can be resumed");
            File.WriteAllText(Path.Combine(root, "stop"), "");
            Wait(() => workspace.LocalPreviewText.Length == 0 && workspace.LocalPreviewPorts.All(row => row.Proof.Port != port),
                "service exit retires the old selected socket and clears its pixels without an HTTP poll");
            Require(File.ReadAllLines(requestFile).SequenceEqual(["/", "/pdf", "/broken", "/image", "/"]),
                "only five explicit preview GETs reach the fixture");

            void ClickVisible(Button button)
            {
                button.BringIntoView();
                Pump(50);
                Click(window!, button, settleMs: 0);
            }
            Console.WriteLine("Local preview: owning terminal discovery, explicit bounded loads, address edit, PDF/raster errors and listener retirement.");
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            folder.Delete(recursive: true);
        }

        static void Wait(Func<bool> ready, string failure)
        {
            var clock = Stopwatch.StartNew();
            while (!ready() && clock.Elapsed < TimeSpan.FromSeconds(10)) Pump(25);
            Require(ready(), failure);
            Pump(85);
        }
    }
}
