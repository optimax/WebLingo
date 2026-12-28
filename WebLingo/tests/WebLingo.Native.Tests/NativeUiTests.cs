using System.Diagnostics;
using System.Text;
using WebLingo.Cli;
using WebLingo.Runtime;
using Xunit;

namespace WebLingo.Native.Tests;

/// <summary>
/// Automated tests for the optional <c>ui:native</c> module (<c>Documents/weblingo-gui-proposal.md</c>, Parts 1–2):
/// scheme resolution, WASP site refusal, managed .NET diagnostic, headless Tier 1 imperative controls,
/// Tier 2 <c>.nuiform</c> hydration + dynamic property fallback, and the async event pump.
/// All tests run strictly headlessly with zero visible desktop windows.
/// </summary>
public sealed class NativeUiTests
{
    private static readonly string NativeDir = Path.Combine(NativeTestEnvironment.RepoRoot, "WebLingo", "publish", "native");
    private static readonly string NativeWeBlingo = Path.Combine(NativeDir, "weblingo.exe");
    private static readonly string NativeWasp = Path.Combine(NativeDir, "wasp.exe");
    private static readonly string NativeUiDll = Path.Combine(NativeDir, "ui", "native.dll");

    [Fact]
    public void DefaultSchemesIncludeUiFolder()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-ui-scheme-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var script = Path.Combine(tempDir, "app.wlg");
            Assert.True(WebLingoSchemes.TryLoad(script, WebLingoSchemes.ConfigurationFile,
                new Dictionary<string, string>(StringComparer.Ordinal), out var schemes, out var error), error);
            Assert.True(schemes.TryGetValue("ui", out var uiFolder));
            Assert.Equal(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "ui")), uiFolder);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ManagedBuildReportsClearDiagnosticForUiNative()
    {
        var schemes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["std"] = Path.Combine(AppContext.BaseDirectory, "std"),
            ["ui"] = Path.Combine(AppContext.BaseDirectory, "ui")
        };
        var loader = new WebLingoNativeModuleLoader(schemes, new WebLingoBuiltinRegistry());
        Assert.True(loader.Names("ui:native"));
        Assert.False(loader.TryResolve("app.wlg", "ui:native", out _, out var error));
        Assert.NotNull(error);
        Assert.Contains("native WebLingo builds", error, StringComparison.Ordinal);
    }

    [Fact]
    public void WaspSitesRefuseUiNative()
    {
        Assert.True(WebLingoNativeModuleLoader.RefusedBySites.TryGetValue("ui:native", out var reason));
        Assert.Contains("no desktop UI", reason, StringComparison.Ordinal);

        var schemes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["std"] = Path.Combine(AppContext.BaseDirectory, "std"),
            ["ui"] = Path.Combine(AppContext.BaseDirectory, "ui")
        };
        var loader = new WebLingoNativeModuleLoader(schemes, new WebLingoBuiltinRegistry())
        {
            Refused = WebLingoNativeModuleLoader.RefusedBySites
        };
        Assert.False(loader.TryResolve("page.wasp", "ui:native", out _, out var error));
        Assert.Equal(reason, error);
    }

    [NativeBinariesFact]
    public void NativeUiHeadlessTier1Tier2AndAsyncEventPump()
    {
        if (!File.Exists(NativeUiDll)) return;

        var tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-ui-native-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var nuiformPath = Path.Combine(tempDir, "settings.nuiform");
            File.WriteAllText(nuiformPath, """
                <Form Name="SettingsForm" Framework="multiplatform" Text="Settings" Width="400" Height="240">
                  <StackPanel Name="root" Dock="Fill" Spacing="8" Padding="12">
                    <Label Name="lblTitle" Text="Cross-Platform Settings" />
                    <CheckBox Name="chkDark" Text="Dark Theme" Checked="True" />
                    <Card Name="infoCard" Title="Summary" Subtitle="Ready" />
                    <Button Name="btnSave" Text="Save" IsDefault="True" />
                  </StackPanel>
                </Form>
                """, new UTF8Encoding(false));

            var script = Path.Combine(tempDir, "test_ui.wlg");
            File.WriteAllText(script, """
                import ui from "ui:native";
                import { writeLn } from "std:console";

                writeLn($"platform={ui.platform()}");
                writeLn($"theme={ui.themeMode()}");
                writeLn($"screens={ui.screens().length}");

                const form = new ui.Form({ title: "Headless Test", width: 320, height: 180 });
                const stack = form.add(new ui.StackPanel({ dock: "fill", spacing: 8, padding: 12 }));
                const lbl = stack.add(new ui.Label({ name: "lblCount", text: "Count: 0" }));
                const btn = stack.add(new ui.Button({ name: "btnGo", text: "Go", isDefault: true }));
                const chk = stack.add(new ui.CheckBox({ name: "chkFlag", text: "Enable", checked: true }));
                const pb = stack.add(new ui.ProgressBar({ name: "pbWork", minimum: 0, maximum: 100, value: 42 }));
                const lb = stack.add(new ui.ListBox({ name: "lbItems", items: ["Alpha", "Beta", "Gamma"], selectedIndex: 1 }));

                var clicks = 0;
                btn.onClick(async (ev) => {
                  await delay(10);
                  clicks = clicks + 1;
                  lbl.text = $"Count: {clicks} ({ev["targetName"]})";
                });

                btn.performClick();
                await delay(50);

                const bmp = form.renderToBitmap();
                var nonZero = 0;
                const px = bmp["pixels"];
                for (var i = 0; i < px.length; i = i + 4) {
                  if (px[i] != 0 || px[i + 1] != 0 || px[i + 2] != 0) {
                    nonZero = 1;
                    break;
                  }
                }
                writeLn($"tier1={lbl.text}|chk={chk.checked}|pb={pb.value}|sel={lb.selectedItem}|bmp={bmp["width"]}x{bmp["height"]}|nz={nonZero}");
                form.dispose();

                const hydrated = ui.loadForm("settings.nuiform");
                const chkDark = hydrated.find("chkDark");
                const infoCard = hydrated.find("infoCard");
                const btnSave = hydrated.find("btnSave");
                infoCard.subtitle = "Updated";
                var saved = false;
                btnSave.onClick((ev) => { saved = true; });
                btnSave.performClick();
                await delay(30);
                const hbmp = hydrated.renderToBitmap();
                writeLn($"tier2={hydrated.title}|dark={chkDark.checked}|card={infoCard.title}/{infoCard.subtitle}|saved={saved}|bmp={hbmp["width"]}x{hbmp["height"]}");
                hydrated.dispose();
                """, new UTF8Encoding(false));

            var run = RunProcess(NativeWeBlingo, [script], tempDir);
            Assert.True(run.ExitCode == 0, $"weblingo exit {run.ExitCode}\nSTDOUT:\n{run.StdOut}\nSTDERR:\n{run.StdErr}");
            var lines = run.StdOut.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Contains("platform=windows", lines);
            Assert.Contains("theme=system", lines);
            Assert.Contains("tier1=Count: 1 (btnGo)|chk=true|pb=42|sel=Beta|bmp=320x180|nz=1", lines);
            Assert.Contains("tier2=Settings|dark=true|card=Summary/Updated|saved=true|bmp=400x240", lines);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public void NativeUiPart3MenusToolBarStatusBarAndTrayIcon()
    {
        if (!File.Exists(NativeUiDll)) return;

        var tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-ui-part3-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var script = Path.Combine(tempDir, "test_menus.wlg");
            File.WriteAllText(script, """
                import ui from "ui:native";
                import { writeLn } from "std:console";

                const form = new ui.Form({ title: "Menu Test", width: 420, height: 260 });

                const mainMenu = new ui.MainMenu();
                const fileMenu = mainMenu.addItem("&File");
                const openItem = fileMenu.addItem("&Open", "Ctrl+O");
                fileMenu.addSeparator();
                const exitItem = fileMenu.addItem("E&xit", "Alt+F4");
                form.setMenu(mainMenu);

                var menuClicks = 0;
                openItem.onClick((ev) => { menuClicks = menuClicks + 1; });
                openItem.performClick();

                const toolbar = form.add(new ui.ToolBar({ dock: "top" }));
                const tbSave = toolbar.addButton("Save", "Save document");
                tbSave.isToggle = true;
                toolbar.addSeparator();
                var toolClicks = 0;
                tbSave.onClick((ev) => { toolClicks = toolClicks + 1; });
                tbSave.performClick();

                const status = form.add(new ui.StatusBar({ dock: "bottom" }));
                const p0 = status.addPanel("Ready", 140, true);
                const p1 = status.addPanel("Ln 1", 80, false);
                status.setPanelText(p1, "Ln 42");

                const ctx = new ui.ContextMenu();
                const ctxCopy = ctx.addItem("Copy", "Ctrl+C");
                form.setContextMenu(ctx);

                const tray = new ui.TrayIcon({ toolTip: "WebLingo Tray", visible: false });
                tray.setContextMenu(ctx);

                await delay(40);
                const bmp = form.renderToBitmap();
                writeLn($"menu={mainMenu.itemCount}/{fileMenu.itemCount}/{openItem.shortcut}/{menuClicks}");
                writeLn($"toolbar={toolbar.buttonCount}/{tbSave.checked}/{toolClicks}");
                writeLn($"status={status.panelCount}/{status.getPanelText(p0)}/{status.getPanelText(p1)}");
                writeLn($"tray={tray.toolTip}/{tray.visible}|ctx={ctx.itemCount}/{ctxCopy.shortcut}|bmp={bmp["width"]}x{bmp["height"]}");
                tray.dispose();
                form.dispose();
                """, new UTF8Encoding(false));

            var run = RunProcess(NativeWeBlingo, [script], tempDir);
            Assert.True(run.ExitCode == 0, $"weblingo exit {run.ExitCode}\nSTDOUT:\n{run.StdOut}\nSTDERR:\n{run.StdErr}");
            var lines = run.StdOut.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Contains("menu=1/3/Ctrl+O/1", lines);
            Assert.Contains("toolbar=2/true/1", lines);
            Assert.Contains("status=2/Ready/Ln 42", lines);
            Assert.Contains("tray=WebLingo Tray/false|ctx=1/Ctrl+C|bmp=420x260", lines);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public void NativeUiPart4RichControls()
    {
        if (!File.Exists(NativeUiDll)) return;

        var tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-ui-part4-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var script = Path.Combine(tempDir, "test_rich.wlg");
            File.WriteAllText(script, """
                import ui from "ui:native";
                import { writeLn } from "std:console";

                const form = new ui.Form({ title: "Rich Controls", width: 640, height: 420 });
                const tabs = form.add(new ui.TabControl({ dock: "fill" }));

                const tabData = tabs.addTab("Data");
                const grid = tabData.add(new ui.DataGrid({ dock: "fill" }));
                grid.setColumns(["Name", { header: "Score", width: 90, editable: true }]);
                grid.setRows([["Zoe", 90], ["Ada", 99], ["Bob", 85]]);
                grid.sortBy(0, true);
                grid.setCell(0, 1, "100");

                const tabCode = tabs.addTab("Code");
                const split = tabCode.add(new ui.SplitContainer({ dock: "fill" }));
                split.splitterDistance = 180;
                const tree = split.panel1.add(new ui.TreeView({ dock: "fill" }));
                tree.addRoot("src", ["main.wlg", "ui.wlg"]);
                const editor = split.panel2.add(new ui.CodeEditor({ dock: "fill" }));
                editor.language = "csharp";
                editor.text = "class A {\n  int X;\n}\n";
                editor.goToLine(1);

                const tabGfx = tabs.addTab("Graphics");
                const gp = tabGfx.add(new ui.GridPanel({ dock: "fill" }));
                gp.setColumns("*,*");
                gp.setRows("*,Auto");
                const pb = gp.add(new ui.PaintBox({ gridRow: 0, gridColumn: 0 }));
                pb.fillRect(0, 0, 120, 80, "#224488");
                pb.fillEllipse(10, 10, 40, 40, "#FFCC00");
                pb.drawLine(0, 0, 100, 60, "#FFFFFF", 2);
                pb.drawText("Hi", 10, 50, 80, 20, "#FFFFFF");

                const svg = gp.add(new ui.SvgImage({ gridRow: 0, gridColumn: 1 }));
                svg.loadSvg('<svg width="32" height="32" viewBox="0 0 32 32"><circle cx="16" cy="16" r="12" fill="#3559D6"/></svg>');

                const lv = gp.add(new ui.ListView({ gridRow: 1, gridColumn: 0, height: 60 }));
                lv.addColumn("File", 120);
                lv.addItem("readme.md", ["1 KB"]);

                const dp = gp.add(new ui.DateTimePicker({ gridRow: 1, gridColumn: 1 }));
                dp.date = "2026-12-28";

                const nud = new ui.NumericUpDown({ minimum: 0, maximum: 50, value: 25 });
                const trk = new ui.TrackBar({ minimum: 0, maximum: 100, value: 75 });

                tabs.selectedIndex = 2;
                const bmp = form.renderToBitmap();

                writeLn($"grid={grid.columnCount}x{grid.rowCount}/{grid.getCell(0, 0)}:{grid.getCell(0, 1)}");
                writeLn($"code={editor.language}/{editor.lineCount}/{editor.caretOffset > 0}|tree={tree.rootCount}/{tree.selectedText}");
                writeLn($"gfx=pb:{pb.commandCount}|lv:{lv.columnCount}x{lv.itemCount}|dp:{dp.date}|tabs:{tabs.tabCount}/{tabs.selectedIndex}");
                writeLn($"inputs=nud:{nud.value}|trk:{trk.value}|bmp={bmp["width"]}x{bmp["height"]}");
                nud.dispose();
                trk.dispose();
                form.dispose();
                """, new UTF8Encoding(false));

            var run = RunProcess(NativeWeBlingo, [script], tempDir);
            Assert.True(run.ExitCode == 0, $"weblingo exit {run.ExitCode}\nSTDOUT:\n{run.StdOut}\nSTDERR:\n{run.StdErr}");
            var lines = run.StdOut.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Contains("grid=2x3/Ada:100", lines);
            Assert.Contains("code=cs/4/true|tree=1/src", lines);
            Assert.Contains("gfx=pb:4|lv:1x1|dp:2026-12-28|tabs:3/2", lines);
            Assert.Contains("inputs=nud:25|trk:75|bmp=640x420", lines);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [NativeBinariesFact]
    public void NativeUiPart5ThemesMvvmAndNuiformBindings()
    {
        if (!File.Exists(NativeUiDll)) return;

        var tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-ui-part5-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var script = Path.Combine(tempDir, "test_mvvm.wlg");
            File.WriteAllText(script, """
                import ui from "ui:native";
                import { writeLn } from "std:console";

                const themes = ui.themes();
                ui.setTheme("obsidian");

                const xml = '<Form Name="ProfileForm" Framework="multiplatform" Text="Profile" Width="400" Height="220">' +
                  '<StackPanel Name="root" Dock="Fill" Spacing="8" Padding="12">' +
                    '<TextBox Name="txtName" Text="{Bind userName, Mode=TwoWay}" />' +
                    '<CheckBox Name="chkDark" Text="Dark" Checked="{Bind darkMode, Mode=TwoWay}" />' +
                    '<Button Name="btnSave" Text="Save" OnClick="onSaveClick" />' +
                  '</StackPanel>' +
                '</Form>';

                const form = ui.parseForm(xml);
                form.setTheme({ name: "Accent", isDark: true, accent: "#FF5500" });

                const nameObs = new ui.Observable("Ada");
                const darkObs = new ui.Observable(true);
                var obsEvents = 0;
                nameObs.onChange((ev) => { obsEvents = obsEvents + 1; });

                const boundCount = form.bindModel({ userName: nameObs, darkMode: darkObs });
                const txt = form.find("txtName");
                const chk = form.find("chkDark");
                const initSync = $"{txt.text}/{chk.checked}";

                // Observable -> Control
                nameObs.value = "Grace";
                darkObs.value = false;
                const afterObs = $"{txt.text}/{chk.checked}";

                // Control -> Observable (two-way)
                txt.text = "Alan";
                chk.checked = true;
                const afterCtrl = $"{nameObs.value}/{darkObs.value}";

                // .nuiform OnClick handler auto-wiring
                var savedName = "";
                const wiredCount = form.bindHandlers({
                  onSaveClick: (ev) => { savedName = nameObs.value; }
                });
                form.find("btnSave").performClick();
                await delay(40);

                const bmp = form.renderToBitmap();
                ui.resetTheme();

                writeLn($"themes={themes.length}|bound={boundCount}|wired={wiredCount}");
                writeLn($"sync={initSync}->{afterObs}->{afterCtrl}|obsEv={obsEvents}|saved={savedName}|bmp={bmp["width"]}x{bmp["height"]}");
                nameObs.dispose();
                darkObs.dispose();
                form.dispose();
                """, new UTF8Encoding(false));

            var run = RunProcess(NativeWeBlingo, [script], tempDir);
            Assert.True(run.ExitCode == 0, $"weblingo exit {run.ExitCode}\nSTDOUT:\n{run.StdOut}\nSTDERR:\n{run.StdErr}");
            var lines = run.StdOut.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Contains("themes=13|bound=2|wired=1", lines);
            Assert.Contains("sync=Ada/true->Grace/false->Alan/true|obsEv=2|saved=Alan|bmp=400x220", lines);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void MainThreadLoopPumpsPostedWorkAndCompletes()
    {
        var ran = false;
        var executedOnCallerThread = false;
        var callerThreadId = Environment.CurrentManagedThreadId;

        var exit = WebLingoCommandThread.Run(() =>
        {
            Assert.NotEqual(callerThreadId, Environment.CurrentManagedThreadId);
            Assert.True(WebLingoMainThreadLoop.TryPost(() =>
            {
                ran = true;
                executedOnCallerThread = Environment.CurrentManagedThreadId == callerThreadId;
            }));
            return 7;
        });

        Assert.Equal(7, exit);
        Assert.True(ran);
        Assert.True(executedOnCallerThread);
        Assert.False(WebLingoMainThreadLoop.TryPost(() => { }));
    }

    [NativeBinariesFact]
    public void NativeUiGuiExamplesCompileCleanly()
    {
        if (!File.Exists(NativeUiDll)) return;
        var guiDir = Path.Combine(NativeTestEnvironment.RepoRoot, "Examples.wlg", "gui");
        foreach (var file in new[] { "hello-ui.wlg", "settings-app.wlg" })
        {
            var full = Path.Combine(guiDir, file);
            Assert.True(File.Exists(full), $"Missing GUI sample '{full}'.");
            var check = RunProcess(NativeWeBlingo, ["check", full], guiDir);
            Assert.True(check.ExitCode == 0, $"weblingo check {file} failed:\n{check.StdErr}");
        }
    }

    [NativeBinariesFact]
    public void NativeWaspRejectsUiNative()
    {
        if (!File.Exists(NativeWasp)) return;

        var tempDir = Path.Combine(Path.GetTempPath(), $"weblingo-ui-wasp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var page = Path.Combine(tempDir, "index.wasp");
            File.WriteAllText(page, "<% import ui from \"ui:native\"; %>", new UTF8Encoding(false));
            var run = RunProcess(NativeWasp, ["check", page], tempDir);
            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains("WL2015", run.StdErr, StringComparison.Ordinal);
            Assert.Contains("no desktop UI", run.StdErr, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static (int ExitCode, string StdOut, string StdErr) RunProcess(string exe, string[] args, string workingDirectory)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {exe}");
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        Assert.True(proc.WaitForExit(30_000), $"{exe} timed out.");
        return (proc.ExitCode, stdout, stderr);
    }
}
