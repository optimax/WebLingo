using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using WebLingo.Embed;
using Xunit;

namespace WebLingo.Embed.Tests;

public sealed class MaxLingoEmbedTests
{
    [Fact]
    public unsafe void VersionAndAbiMetadataArePopulated()
    {
        delegate* unmanaged[Cdecl]<int> abiVersion = &MaxLingoExports.AbiVersion;
        delegate* unmanaged[Cdecl]<byte*> getVersion = &MaxLingoExports.Version;

        Assert.Equal(1, MaxLingoEngine.AbiVersion);
        Assert.Equal(1, abiVersion());
        Assert.StartsWith("MaxLingo ", MaxLingoEngine.VersionString, StringComparison.Ordinal);

        var version = Marshal.PtrToStringUTF8((nint)getVersion());
        Assert.Equal(MaxLingoEngine.VersionString, version);
    }

    [Fact]
    public void CheckValidAndSyntaxErrorReportLineAndColumn()
    {
        var engine = new MaxLingoEngine();

        var ok = engine.Check("var x = 1 + 2;");
        Assert.True(ok.Ok);
        Assert.Equal(MaxLingoStatus.Ok, ok.Status);
        Assert.Empty(ok.Diagnostics);

        var bad = engine.Check("var x = 1;\nvar y = ;", "macro.maxl");
        Assert.False(bad.Ok);
        Assert.Equal(MaxLingoStatus.CompileError, bad.Status);
        Assert.NotEmpty(bad.Diagnostics);
        Assert.Equal(2, bad.Diagnostics[0].Line);
        Assert.True(bad.Diagnostics[0].Column >= 1);
        Assert.Contains("macro.maxl(2,", bad.ErrorText, StringComparison.Ordinal);
    }

    [Fact]
    public void RunSupportsStdConsoleMathCsvCryptoAndAsyncAwait()
    {
        var engine = new MaxLingoEngine();
        var script = """
            import { writeLn } from "std:console";
            import { sqrt, round } from "std:math";
            import { parse } from "std:csv";
            import { sha256 } from "std:crypto";

            async function compute() {
                await delay(5);
                var rows = parse("name,val\na,10\nb,20", true);
                var digest = sha256("maxlingo").toHex();
                writeLn("sqrt=" + round(sqrt(81)).toString() + ";rows=" + rows.length.toString() + ";b=" + rows[1]["val"] + ";hash=" + digest.slice(0, 8));
            }
            await compute();
            """;

        var result = engine.Run(script, "features.maxl");
        Assert.True(result.Ok, result.ErrorText);
        Assert.Equal("sqrt=9;rows=2;b=20;hash=58eb1b85\n", result.Output.Replace("\r\n", "\n"));
    }

    [Fact]
    public void SandboxBlocksHostFileSystemAndNetworkModules()
    {
        var engine = new MaxLingoEngine();
        var result = engine.Check("""import { readText } from "std:fs";""");
        Assert.False(result.Ok);
        Assert.Equal(MaxLingoStatus.CompileError, result.Status);
        Assert.Contains("std:fs", result.ErrorText, StringComparison.Ordinal);
    }

    [Fact]
    public void ParametersAndOutputStreamingWork()
    {
        var engine = new MaxLingoEngine();
        engine.SetParam("title", "MarkPad");
        var chunks = new List<string>();
        engine.OutputCallback = text => chunks.Add(text);

        var result = engine.Run("""
            param title;
            import { write, writeLn } from "std:console";
            write("Hello, ");
            writeLn(title + "!");
            """);

        Assert.True(result.Ok, result.ErrorText);
        Assert.Equal("Hello, MarkPad!\n", result.Output.Replace("\r\n", "\n"));
        Assert.Equal("Hello, MarkPad!\n", string.Concat(chunks).Replace("\r\n", "\n"));
    }

    [Fact]
    public void HostFunctionsAndVirtualModulesExchangePrimitivesJsonAndCatchableErrors()
    {
        var engine = new MaxLingoEngine();
        var buffer = "# Draft\nHello world";

        Assert.True(engine.RegisterFunction("__mp_get_text", 0, call =>
        {
            return call.ReturnString(buffer);
        }));
        Assert.True(engine.RegisterFunction("__mp_set_text", 1, call =>
        {
            buffer = call.GetArgString(0);
            call.ReturnInt64(buffer.Length);
            return true;
        }));
        Assert.True(engine.RegisterFunction("__mp_echo_json", 1, call =>
        {
            var kind = call.GetArgKind(0);
            var json = call.GetArgJson(0);
            return call.ReturnJson($"{{\"kind\":{(int)kind},\"payload\":{json}}}");
        }));
        Assert.True(engine.RegisterFunction("__mp_fail", 1, call =>
        {
            call.SetError("MP1001", "Rejected: " + call.GetArgString(0));
            return false;
        }));

        Assert.True(engine.RegisterModule("markpad:editor", """
            export function getText() { return __mp_get_text(); }
            export function setText(s) { return __mp_set_text(s); }
            export function echoJson(v) { return __mp_echo_json(v); }
            export function fail(msg) { return __mp_fail(msg); }
            """));

        var result = engine.Run("""
            import { writeLn } from "std:console";
            import { getText, setText, echoJson, fail } from "markpad:editor";

            var old = getText();
            var n = setText(old + "\nLine 3");
            var echoed = echoJson([10, 20, 30]);
            var caught = "";
            try {
                fail("readonly");
            } catch (e) {
                caught = e.code + ":" + e.message;
            }
            writeLn("len=" + n.toString() + ";kind=" + echoed["kind"].toString() + ";sum=" + (echoed["payload"][0] + echoed["payload"][2]).toString() + ";err=" + caught);
            """);

        Assert.True(result.Ok, result.ErrorText);
        Assert.Equal("len=26;kind=5;sum=40;err=MP1001:Rejected: readonly\n", result.Output.Replace("\r\n", "\n"));
        Assert.Equal("# Draft\nHello world\nLine 3", buffer);
    }

    [Fact]
    public void CompileAndRunBytecodeRoundTrip()
    {
        var engine = new MaxLingoEngine();
        var compiled = engine.Compile("""
            import { writeLn } from "std:console";
            var sum = 0;
            for (var i = 1; i <= 10; i++) { sum += i; }
            writeLn("sum=" + sum.toString());
            """, "sum.maxl");

        Assert.True(compiled.Ok, compiled.ErrorText);
        Assert.True(compiled.Bytecode.Length > 16);

        var run = engine.RunBytecode(compiled.Bytecode);
        Assert.True(run.Ok, run.ErrorText);
        Assert.Equal("sum=55\n", run.Output.Replace("\r\n", "\n"));
    }

    [Fact]
    public void InstructionBudgetStopsRunawayLoop()
    {
        var engine = new MaxLingoEngine { MaxInstructions = 5_000 };
        var result = engine.Run("var i = 0; while (true) { i++; }");

        Assert.False(result.Ok);
        Assert.Equal(MaxLingoStatus.BudgetExceeded, result.Status);
        Assert.Single(result.Diagnostics);
        Assert.Equal("WL3003", result.Diagnostics[0].Code);
    }

    [Fact]
    public void WallClockTimeoutCancelsInfiniteLoop()
    {
        var engine = new MaxLingoEngine { TimeoutMilliseconds = 75 };
        var result = engine.Run("var i = 0; while (true) { i++; }");

        Assert.False(result.Ok);
        Assert.Equal(MaxLingoStatus.Cancelled, result.Status);
        Assert.Single(result.Diagnostics);
        Assert.Equal("WL3004", result.Diagnostics[0].Code);
    }

    [Fact]
    public void InvalidBytecodeReportsCompileError()
    {
        var engine = new MaxLingoEngine();
        var result = engine.RunBytecode([1, 2, 3, 4]);

        Assert.False(result.Ok);
        Assert.Equal(MaxLingoStatus.CompileError, result.Status);
        Assert.NotEmpty(result.Diagnostics);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int NativeMultiplyCallback(nint callHandle, nint userData)
    {
        delegate* unmanaged[Cdecl]<nint, int, long> argInt64 = &MaxLingoExports.CallArgInt64;
        delegate* unmanaged[Cdecl]<nint, int, double> argDouble = &MaxLingoExports.CallArgDouble;
        delegate* unmanaged[Cdecl]<nint, double, void> retDouble = &MaxLingoExports.CallReturnDouble;

        var factor = (long)userData;
        var a = argInt64(callHandle, 0);
        var b = argDouble(callHandle, 1);
        retDouble(callHandle, a * b * factor);
        return 0;
    }

    [Fact]
    public unsafe void CAbiExportsRoundTripThroughNativePointers()
    {
        delegate* unmanaged[Cdecl]<nint> engineCreate = &MaxLingoExports.EngineCreate;
        delegate* unmanaged[Cdecl]<nint, void> engineDestroy = &MaxLingoExports.EngineDestroy;
        delegate* unmanaged[Cdecl]<nint, byte*, int, delegate* unmanaged[Cdecl]<nint, nint, int>, nint, int> registerFn =
            &MaxLingoExports.EngineRegisterFunction;
        delegate* unmanaged[Cdecl]<nint, byte*, int, byte*, nint> run = &MaxLingoExports.Run;
        delegate* unmanaged[Cdecl]<nint, int> resultOk = &MaxLingoExports.ResultOk;
        delegate* unmanaged[Cdecl]<nint, int> resultStatus = &MaxLingoExports.ResultStatus;
        delegate* unmanaged[Cdecl]<nint, int*, byte*> resultOutput = &MaxLingoExports.ResultOutput;
        delegate* unmanaged[Cdecl]<nint, void> resultDestroy = &MaxLingoExports.ResultDestroy;

        var engine = engineCreate();
        Assert.NotEqual(0, engine);
        try
        {
            var fnName = Encoding.UTF8.GetBytes("scale_mul\0");
            var src = Encoding.UTF8.GetBytes("""
                import { writeLn } from "std:console";
                writeLn("val=" + scale_mul(6, 2.5).toString());
                """);
            var fileName = Encoding.UTF8.GetBytes("abi.maxl\0");

            fixed (byte* pName = fnName)
            fixed (byte* pSrc = src)
            fixed (byte* pFile = fileName)
            {
                var reg = registerFn(engine, pName, 2, &NativeMultiplyCallback, (nint)2);
                Assert.Equal(1, reg);

                var res = run(engine, pSrc, src.Length, pFile);
                Assert.NotEqual(0, res);
                try
                {
                    Assert.Equal(1, resultOk(res));
                    Assert.Equal((int)MaxLingoStatus.Ok, resultStatus(res));
                    int outLen = 0;
                    var outPtr = resultOutput(res, &outLen);
                    var output = Encoding.UTF8.GetString(outPtr, outLen).Replace("\r\n", "\n");
                    Assert.Equal("val=30.0\n", output);
                }
                finally
                {
                    resultDestroy(res);
                }
            }
        }
        finally
        {
            engineDestroy(engine);
        }
    }

    [Fact]
    public void EmbedProjectHasRequiredNuGetMetadata()
    {
        var solutionDir = FindSolutionDirectory();
        var repoRoot = Directory.GetParent(solutionDir)!.FullName;
        var embedDir = Path.Combine(solutionDir, "src", "WebLingo.Embed");
        var csprojPath = Path.Combine(embedDir, "WebLingo.Embed.csproj");

        var doc = XDocument.Load(csprojPath);
        string? Prop(string name) => doc.Descendants(name).FirstOrDefault()?.Value.Trim();

        Assert.Equal("true", Prop("IsPackable"));
        Assert.Equal("WebLingo.Embed", Prop("PackageId"));
        Assert.Matches(@"^\d+\.\d+\.\d+([-.][0-9A-Za-z.]+)?$", Prop("PackageVersion") ?? "");
        Assert.Equal("MIT", Prop("PackageLicenseExpression"));
        Assert.Equal("README.md", Prop("PackageReadmeFile"));
        Assert.True(File.Exists(Path.Combine(embedDir, "README.md")), "WebLingo.Embed/README.md must exist.");
        Assert.True(File.Exists(Path.Combine(repoRoot, "LICENSE")), "Repository LICENSE must exist.");
    }

    [Fact]
    public void EmbedClosureHasZeroThirdPartyPackageDependencies()
    {
        var solutionDir = FindSolutionDirectory();
        var startProject = Path.Combine(solutionDir, "src", "WebLingo.Embed", "WebLingo.Embed.csproj");

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();
        queue.Enqueue(Path.GetFullPath(startProject));
        var packages = new List<string>();

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!visited.Add(current)) continue;

            var doc = XDocument.Load(current);
            var dir = Path.GetDirectoryName(current)!;

            foreach (var pr in doc.Descendants("ProjectReference"))
            {
                var include = pr.Attribute("Include")?.Value;
                if (string.IsNullOrWhiteSpace(include)) continue;
                var normalized = include.Replace('\\', Path.DirectorySeparatorChar);
                queue.Enqueue(Path.GetFullPath(Path.Combine(dir, normalized)));
            }

            foreach (var pkg in doc.Descendants("PackageReference"))
            {
                var include = pkg.Attribute("Include")?.Value ?? "(unknown)";
                packages.Add($"{Path.GetFileName(current)} -> {include}");
            }
        }

        Assert.Equal(19, visited.Count);
        Assert.Empty(packages);
    }

    private static string FindSolutionDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WebLingo.slnx"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate WebLingo.slnx from test output directory.");
    }
}
