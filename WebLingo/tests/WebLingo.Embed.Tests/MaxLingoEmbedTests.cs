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

        Assert.Equal(2, MaxLingoEngine.AbiVersion);
        Assert.Equal(2, abiVersion());
        Assert.Equal("0.27.0", MaxLingoEngine.ProductVersion);
        Assert.StartsWith("MaxLingo 0.27.0 ", MaxLingoEngine.VersionString, StringComparison.Ordinal);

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

    [Fact]
    public void CancelDuringRunEndsOnlyThatRunAndDoesNotCancelNextRun()
    {
        using var engine = new MaxLingoEngine();
        engine.RegisterFunction("stop_now", 0, call =>
        {
            engine.Cancel();
            call.SetError("Stopped", "Limit reached.");
            return false;
        });

        var first = engine.Run("""
            try { stop_now(); } catch (e) { }
            var i = 0;
            while (true) { i++; }
            """);
        Assert.False(first.Ok);
        Assert.Equal(MaxLingoStatus.Cancelled, first.Status);

        var second = engine.Run("""
            import { writeLn } from "std:console";
            writeLn("still-alive");
            """);
        Assert.True(second.Ok, second.ErrorText);
        Assert.Equal("still-alive\n", second.Output.Replace("\r\n", "\n"));

        // Cancel while nothing is running does not cancel a later run either.
        engine.Cancel();
        var third = engine.Run("""
            import { writeLn } from "std:console";
            writeLn("after-idle-cancel");
            """);
        Assert.True(third.Ok, third.ErrorText);
        Assert.Equal("after-idle-cancel\n", third.Output.Replace("\r\n", "\n"));
    }

    [Fact]
    public void RetainedScriptFunctionIsCallableLaterWithCapturedGlobalsAndTypedValues()
    {
        using var engine = new MaxLingoEngine();
        MaxLingoFunction? listener = null;

        engine.RegisterFunction("add_listener", 1, call =>
        {
            Assert.Equal(MaxLingoValueKind.Function, call.GetArgKind(0));
            listener = call.GetArgFunction(0);
            Assert.NotNull(listener);
            call.ReturnNull();
            return true;
        });

        var run = engine.Run("""
            import { writeLn } from "std:console";
            var total = 10;
            function onEvent(delta, label, flag, payload) {
                total = total + delta;
                writeLn(label + ":" + total.toString() + ":" + flag.toString() + ":" + payload["k"].toString());
                return { sum: total, ok: flag, name: label };
            }
            add_listener(onEvent);
            """);
        Assert.True(run.Ok, run.ErrorText);
        Assert.NotNull(listener);

        var r1 = engine.Call(listener!,
            MaxLingoValue.FromInt64(5),
            MaxLingoValue.FromString("click"),
            MaxLingoValue.FromBool(true),
            MaxLingoValue.FromJson("{\"k\":7}"));
        Assert.True(r1.Ok, r1.ErrorText);
        Assert.Equal("click:15:true:7\n", r1.Output.Replace("\r\n", "\n"));
        Assert.Equal(MaxLingoValueKind.Map, r1.ReturnValue.Kind);
        Assert.Contains("\"sum\":15", r1.ReturnValue.JsonValue, StringComparison.Ordinal);

        var r2 = engine.Call(listener!,
            MaxLingoValue.FromInt64(27),
            MaxLingoValue.FromString("tick"),
            MaxLingoValue.FromBool(false),
            MaxLingoValue.FromJson("{\"k\":9}"));
        Assert.True(r2.Ok, r2.ErrorText);
        Assert.Equal("tick:42:false:9\n", r2.Output.Replace("\r\n", "\n"));
        Assert.Contains("\"sum\":42", r2.ReturnValue.JsonValue, StringComparison.Ordinal);

        // Releasing the last handle frees the session; subsequent calls report InvalidArgument.
        engine.ReleaseFunction(listener);
        Assert.True(listener!.IsReleased);
        var afterRelease = engine.Call(listener);
        Assert.False(afterRelease.Ok);
        Assert.Equal(MaxLingoStatus.InvalidArgument, afterRelease.Status);
    }

    [Fact]
    public void BoundMethodsEqualityAndFunctionRoundTripThroughHostWork()
    {
        using var engine = new MaxLingoEngine();
        MaxLingoFunction? first = null;
        MaxLingoFunction? second = null;
        MaxLingoFunction? other = null;
        MaxLingoFunction? stored = null;

        engine.RegisterFunction("reg", 2, call =>
        {
            var tag = call.GetArgString(0);
            var fn = call.GetArgFunction(1);
            if (tag == "first") first = fn;
            else if (tag == "second") second = fn;
            else if (tag == "other") other = fn;
            else if (tag == "store") stored = fn;
            call.ReturnNull();
            return true;
        });
        engine.RegisterFunction("get_stored", 0, call => call.ReturnFunction(stored));

        var run = engine.Run("""
            class Counter {
                constructor(start) { this.value = start; }
                bump(n) { this.value = this.value + n; return this.value; }
            }
            var c = new Counter(100);
            var f = c.bump;
            function helper(x) { return x * 3; }
            reg("first", f);
            reg("second", f);
            reg("other", helper);
            reg("store", helper);
            var back = get_stored();
            import { writeLn } from "std:console";
            writeLn("roundtrip=" + back(7).toString());
            """);
        Assert.True(run.Ok, run.ErrorText);
        Assert.Equal("roundtrip=21\n", run.Output.Replace("\r\n", "\n"));
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotNull(other);
        Assert.Equal(first, second);
        Assert.Equal(first!.GetHashCode(), second!.GetHashCode());
        Assert.NotEqual(first, other);

        var r1 = engine.Call(first, MaxLingoValue.FromInt64(5));
        Assert.True(r1.Ok, r1.ErrorText);
        Assert.Equal(MaxLingoValueKind.Int64, r1.ReturnValue.Kind);
        Assert.Equal(105, r1.ReturnValue.Int64Value);

        // Passing a retained function as an argument into another retained function.
        MaxLingoFunction? caller = null;
        engine.RegisterFunction("keep_caller", 1, call =>
        {
            caller = call.GetArgFunction(0);
            call.ReturnNull();
            return true;
        });
        var run2 = engine.Run("""
            function apply(fn, v) { return fn(v); }
            function dbl(x) { return x * 2; }
            keep_caller(apply);
            reg("store", dbl);
            """);
        Assert.True(run2.Ok, run2.ErrorText);
        var applied = engine.Call(caller!, MaxLingoValue.FromFunction(stored!), MaxLingoValue.FromInt64(21));
        Assert.True(applied.Ok, applied.ErrorText);
        Assert.Equal(42, applied.ReturnValue.Int64Value);
    }

    [Fact]
    public void ReentrantCallbackDuringRunPreservesOuterExecutionAndIsolatesErrors()
    {
        using var engine = new MaxLingoEngine();
        MaxLingoFunction? handler = null;
        MaxLingoFunction? throwingHandler = null;
        string? innerError = null;

        engine.RegisterFunction("on_click", 1, call =>
        {
            handler = call.GetArgFunction(0);
            call.ReturnNull();
            return true;
        });
        engine.RegisterFunction("on_bad", 1, call =>
        {
            throwingHandler = call.GetArgFunction(0);
            call.ReturnNull();
            return true;
        });
        engine.RegisterFunction("dispatch_click", 1, call =>
        {
            var res = engine.Call(handler!, "click", MaxLingoValue.FromInt64(call.GetArgInt64(0)));
            if (!res.Ok)
            {
                call.SetError("DISPATCH", res.ErrorText);
                return false;
            }
            call.ReturnInt64(res.ReturnValue.Int64Value);
            return true;
        });
        engine.RegisterFunction("dispatch_bad", 0, call =>
        {
            var res = engine.Call(throwingHandler!, "bad");
            innerError = res.Ok ? null : res.ErrorText;
            call.ReturnBool(!res.Ok && res.Status == MaxLingoStatus.RuntimeError);
            return true;
        });

        var run = engine.Run("""
            import { writeLn } from "std:console";
            function recurse(n) {
                if (n <= 0) { return 1; }
                return 1 + recurse(n - 1);
            }
            on_click(function(depth) { return recurse(depth); });
            on_bad(function() { throw new Error("boom-inside-listener"); });
            var caughtOuter = false;
            var got = 0;
            var badReported = false;
            try {
                got = dispatch_click(80);
                badReported = dispatch_bad();
            } catch (e) {
                caughtOuter = true;
            }
            writeLn("got=" + got.toString() + ";bad=" + badReported.toString() + ";outer=" + caughtOuter.toString());
            """);

        Assert.True(run.Ok, run.ErrorText);
        Assert.Equal("got=81;bad=true;outer=false\n", run.Output.Replace("\r\n", "\n"));
        Assert.NotNull(innerError);
        Assert.Contains("boom-inside-listener", innerError, StringComparison.Ordinal);
    }

    [Fact]
    public void AsyncRetainedCallbackAwaitsTasksAndEnforcesLimits()
    {
        using var engine = new MaxLingoEngine();
        MaxLingoFunction? asyncFn = null;
        MaxLingoFunction? loopFn = null;

        engine.RegisterFunction("keep", 2, call =>
        {
            asyncFn = call.GetArgFunction(0);
            loopFn = call.GetArgFunction(1);
            call.ReturnNull();
            return true;
        });

        var run = engine.Run("""
            async function delayedAdd(a, b) {
                await delay(10);
                return a + b;
            }
            function spin() {
                var i = 0;
                while (true) { i++; }
            }
            keep(delayedAdd, spin);
            """);
        Assert.True(run.Ok, run.ErrorText);

        var ok = engine.Call(asyncFn!, MaxLingoValue.FromInt64(19), MaxLingoValue.FromInt64(23));
        Assert.True(ok.Ok, ok.ErrorText);
        Assert.Equal(MaxLingoValueKind.Int64, ok.ReturnValue.Kind);
        Assert.Equal(42, ok.ReturnValue.Int64Value);

        engine.MaxInstructions = 5_000;
        var budget = engine.Call(loopFn!);
        Assert.False(budget.Ok);
        Assert.Equal(MaxLingoStatus.BudgetExceeded, budget.Status);

        engine.MaxInstructions = long.MaxValue;
        engine.TimeoutMilliseconds = 75;
        var timedOut = engine.Call(loopFn!);
        Assert.False(timedOut.Ok);
        Assert.Equal(MaxLingoStatus.Cancelled, timedOut.Status);

        // Next call after timeout still succeeds cleanly.
        engine.TimeoutMilliseconds = 0;
        var recovered = engine.Call(asyncFn!, MaxLingoValue.FromInt64(1), MaxLingoValue.FromInt64(2));
        Assert.True(recovered.Ok, recovered.ErrorText);
        Assert.Equal(3, recovered.ReturnValue.Int64Value);
    }

    [Fact]
    public void CallbackCanRetainAnotherCallbackAndKeepHeapAliveAfterFirstIsReleased()
    {
        using var engine = new MaxLingoEngine();
        MaxLingoFunction? first = null;
        MaxLingoFunction? second = null;

        engine.RegisterFunction("set_first", 1, call =>
        {
            first = call.GetArgFunction(0);
            call.ReturnNull();
            return true;
        });
        engine.RegisterFunction("set_second", 1, call =>
        {
            second = call.GetArgFunction(0);
            call.ReturnNull();
            return true;
        });

        var run = engine.Run("""
            var n = 5;
            set_first(function() {
                n = n + 10;
                set_second(function() { return n * 2; });
            });
            """);
        Assert.True(run.Ok, run.ErrorText);

        var r1 = engine.Call(first!);
        Assert.True(r1.Ok, r1.ErrorText);
        Assert.NotNull(second);

        first!.Dispose();
        var r2 = engine.Call(second!);
        Assert.True(r2.Ok, r2.ErrorText);
        Assert.Equal(30, r2.ReturnValue.Int64Value);
    }

    [Fact]
    public void CallingFunctionOnDifferentEngineReturnsInvalidArgument()
    {
        using var engine1 = new MaxLingoEngine();
        using var engine2 = new MaxLingoEngine();
        MaxLingoFunction? fn = null;

        engine1.RegisterFunction("keep", 1, call =>
        {
            fn = call.GetArgFunction(0);
            call.ReturnNull();
            return true;
        });

        var run = engine1.Run("keep(() => 7);");
        Assert.True(run.Ok, run.ErrorText);
        Assert.NotNull(fn);

        var wrongEngine = engine2.Call(fn!);
        Assert.False(wrongEngine.Ok);
        Assert.Equal(MaxLingoStatus.InvalidArgument, wrongEngine.Status);
    }

    private sealed class CAbiCallbackState
    {
        public nint Engine;
        public nint CmdFn;
        public nint EventFn;
        public nint StoredFn;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int NativeKeepCmdCallback(nint callHandle, nint userData)
    {
        delegate* unmanaged[Cdecl]<nint, int, int> argKind = &MaxLingoExports.CallArgKind;
        delegate* unmanaged[Cdecl]<nint, int, nint> argFn = &MaxLingoExports.CallArgFunction;
        var state = (CAbiCallbackState)GCHandle.FromIntPtr(userData).Target!;
        if (argKind(callHandle, 0) == (int)MaxLingoValueKind.Function) state.CmdFn = argFn(callHandle, 0);
        if (argKind(callHandle, 1) == (int)MaxLingoValueKind.Function) state.EventFn = argFn(callHandle, 1);
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int NativeRoundTripFnCallback(nint callHandle, nint userData)
    {
        delegate* unmanaged[Cdecl]<nint, int, nint> argFn = &MaxLingoExports.CallArgFunction;
        delegate* unmanaged[Cdecl]<nint, nint, int> retFn = &MaxLingoExports.CallReturnFunction;
        var state = (CAbiCallbackState)GCHandle.FromIntPtr(userData).Target!;
        if (state.StoredFn != 0)
        {
            delegate* unmanaged[Cdecl]<nint, void> releaseFn = &MaxLingoExports.FunctionRelease;
            releaseFn(state.StoredFn);
        }
        state.StoredFn = argFn(callHandle, 0);
        return retFn(callHandle, state.StoredFn) != 0 ? 0 : 1;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int NativeReentrantCallback(nint callHandle, nint userData)
    {
        delegate* unmanaged[Cdecl]<nint, int, long> argInt64 = &MaxLingoExports.CallArgInt64;
        delegate* unmanaged[Cdecl]<nint, long, void> retInt64 = &MaxLingoExports.CallReturnInt64;
        delegate* unmanaged[Cdecl]<nint> argsCreate = &MaxLingoExports.ArgsCreate;
        delegate* unmanaged[Cdecl]<nint, void> argsDestroy = &MaxLingoExports.ArgsDestroy;
        delegate* unmanaged[Cdecl]<nint, long, void> argsPushInt64 = &MaxLingoExports.ArgsPushInt64;
        delegate* unmanaged[Cdecl]<nint, nint, byte*, nint, nint> engineCall = &MaxLingoExports.EngineCall;
        delegate* unmanaged[Cdecl]<nint, int> resultOk = &MaxLingoExports.ResultOk;
        delegate* unmanaged[Cdecl]<nint, long> resultRetInt64 = &MaxLingoExports.ResultReturnInt64;
        delegate* unmanaged[Cdecl]<nint, void> resultDestroy = &MaxLingoExports.ResultDestroy;

        var state = (CAbiCallbackState)GCHandle.FromIntPtr(userData).Target!;
        var args = argsCreate();
        try
        {
            argsPushInt64(args, argInt64(callHandle, 0));
            var res = engineCall(state.Engine, state.CmdFn, null, args);
            try
            {
                if (resultOk(res) == 0) return 1;
                retInt64(callHandle, resultRetInt64(res));
                return 0;
            }
            finally
            {
                resultDestroy(res);
            }
        }
        finally
        {
            argsDestroy(args);
        }
    }

    [Fact]
    public unsafe void CAbiRetainedFunctionsRoundTripThroughNativePointers()
    {
        delegate* unmanaged[Cdecl]<nint> engineCreate = &MaxLingoExports.EngineCreate;
        delegate* unmanaged[Cdecl]<nint, void> engineDestroy = &MaxLingoExports.EngineDestroy;
        delegate* unmanaged[Cdecl]<nint, byte*, int, delegate* unmanaged[Cdecl]<nint, nint, int>, nint, int> registerFn =
            &MaxLingoExports.EngineRegisterFunction;
        delegate* unmanaged[Cdecl]<nint, byte*, int, byte*, nint> run = &MaxLingoExports.Run;
        delegate* unmanaged[Cdecl]<nint, nint, byte*, nint, nint> engineCall = &MaxLingoExports.EngineCall;
        delegate* unmanaged[Cdecl]<nint, void> fnRelease = &MaxLingoExports.FunctionRelease;
        delegate* unmanaged[Cdecl]<nint, int> fnIsReleased = &MaxLingoExports.FunctionIsReleased;
        delegate* unmanaged[Cdecl]<nint, nint, int> fnEquals = &MaxLingoExports.FunctionEquals;
        delegate* unmanaged[Cdecl]<nint> argsCreate = &MaxLingoExports.ArgsCreate;
        delegate* unmanaged[Cdecl]<nint, void> argsDestroy = &MaxLingoExports.ArgsDestroy;
        delegate* unmanaged[Cdecl]<nint, void> argsClear = &MaxLingoExports.ArgsClear;
        delegate* unmanaged[Cdecl]<nint, void> argsPushNull = &MaxLingoExports.ArgsPushNull;
        delegate* unmanaged[Cdecl]<nint, int, void> argsPushBool = &MaxLingoExports.ArgsPushBool;
        delegate* unmanaged[Cdecl]<nint, long, void> argsPushInt64 = &MaxLingoExports.ArgsPushInt64;
        delegate* unmanaged[Cdecl]<nint, double, void> argsPushDouble = &MaxLingoExports.ArgsPushDouble;
        delegate* unmanaged[Cdecl]<nint, byte*, int, int> argsPushString = &MaxLingoExports.ArgsPushString;
        delegate* unmanaged[Cdecl]<nint, byte*, int, int> argsPushJson = &MaxLingoExports.ArgsPushJson;
        delegate* unmanaged[Cdecl]<nint, nint, int> argsPushFn = &MaxLingoExports.ArgsPushFunction;
        delegate* unmanaged[Cdecl]<nint, int> resultOk = &MaxLingoExports.ResultOk;
        delegate* unmanaged[Cdecl]<nint, int> resultStatus = &MaxLingoExports.ResultStatus;
        delegate* unmanaged[Cdecl]<nint, int> resultRetKind = &MaxLingoExports.ResultReturnKind;
        delegate* unmanaged[Cdecl]<nint, int> resultRetBool = &MaxLingoExports.ResultReturnBool;
        delegate* unmanaged[Cdecl]<nint, long> resultRetInt64 = &MaxLingoExports.ResultReturnInt64;
        delegate* unmanaged[Cdecl]<nint, double> resultRetDouble = &MaxLingoExports.ResultReturnDouble;
        delegate* unmanaged[Cdecl]<nint, int*, byte*> resultRetString = &MaxLingoExports.ResultReturnString;
        delegate* unmanaged[Cdecl]<nint, int*, byte*> resultRetJson = &MaxLingoExports.ResultReturnJson;
        delegate* unmanaged[Cdecl]<nint, void> resultDestroy = &MaxLingoExports.ResultDestroy;

        var state = new CAbiCallbackState();
        var stateHandle = GCHandle.Alloc(state);
        var engine = engineCreate();
        state.Engine = engine;
        try
        {
            var keepName = Encoding.UTF8.GetBytes("keep_pair\0");
            var rtName = Encoding.UTF8.GetBytes("roundtrip_fn\0");
            var reName = Encoding.UTF8.GetBytes("invoke_cmd_reentrant\0");
            var src = Encoding.UTF8.GetBytes("""
                var count = 0;
                function bump(delta) {
                    if (delta == null) { count = count + 1; } else { count = count + delta; }
                    return count;
                }
                function inspect(n, flag, i, d, s, payload, fn) {
                    return { n: n == null, flag: flag, sum: i + fn(10), dbl: d, s: s, k: payload["k"] };
                }
                keep_pair(bump, inspect);
                var same = roundtrip_fn(bump);
                var fromSame = same(2);
                var fromReentrant = invoke_cmd_reentrant(3);
                if (fromSame != 2 || fromReentrant != 5) { throw new Error("unexpected=" + fromSame.toString() + "/" + fromReentrant.toString()); }
                """);
            var fileName = Encoding.UTF8.GetBytes("cabi_fn.maxl\0");
            var callName = Encoding.UTF8.GetBytes("inspect\0");
            var strArg = Encoding.UTF8.GetBytes("MarkPad");
            var jsonArg = Encoding.UTF8.GetBytes("{\"k\":7}");

            fixed (byte* pKeep = keepName)
            fixed (byte* pRt = rtName)
            fixed (byte* pRe = reName)
            fixed (byte* pSrc = src)
            fixed (byte* pFile = fileName)
            fixed (byte* pCallName = callName)
            fixed (byte* pStrArg = strArg)
            fixed (byte* pJsonArg = jsonArg)
            {
                var ud = GCHandle.ToIntPtr(stateHandle);
                Assert.Equal(1, registerFn(engine, pKeep, 2, &NativeKeepCmdCallback, ud));
                Assert.Equal(1, registerFn(engine, pRt, 1, &NativeRoundTripFnCallback, ud));
                Assert.Equal(1, registerFn(engine, pRe, 1, &NativeReentrantCallback, ud));

                var runRes = run(engine, pSrc, src.Length, pFile);
                try
                {
                    Assert.Equal(1, resultOk(runRes));
                }
                finally
                {
                    resultDestroy(runRes);
                }

                Assert.NotEqual(0, state.CmdFn);
                Assert.NotEqual(0, state.EventFn);
                Assert.NotEqual(0, state.StoredFn);
                Assert.Equal(0, fnIsReleased(state.CmdFn));
                Assert.Equal(1, fnEquals(state.CmdFn, state.StoredFn));
                Assert.Equal(0, fnEquals(state.CmdFn, state.EventFn));

                var args = argsCreate();
                try
                {
                    argsPushNull(args);
                    argsPushBool(args, 1);
                    argsPushInt64(args, 100);
                    argsPushDouble(args, 2.5);
                    Assert.Equal(1, argsPushString(args, pStrArg, strArg.Length));
                    Assert.Equal(1, argsPushJson(args, pJsonArg, jsonArg.Length));
                    Assert.Equal(1, argsPushFn(args, state.CmdFn));

                    var callRes = engineCall(engine, state.EventFn, pCallName, args);
                    try
                    {
                        Assert.Equal(1, resultOk(callRes));
                        Assert.Equal((int)MaxLingoValueKind.Map, resultRetKind(callRes));
                        int jsonLen = 0;
                        var jsonPtr = resultRetJson(callRes, &jsonLen);
                        var json = Encoding.UTF8.GetString(jsonPtr, jsonLen);
                        Assert.Contains("\"n\":true", json, StringComparison.Ordinal);
                        Assert.Contains("\"flag\":true", json, StringComparison.Ordinal);
                        Assert.Contains("\"sum\":115", json, StringComparison.Ordinal);
                        Assert.Contains("\"dbl\":2.5", json, StringComparison.Ordinal);
                        Assert.Contains("\"s\":\"MarkPad\"", json, StringComparison.Ordinal);
                        Assert.Contains("\"k\":7", json, StringComparison.Ordinal);
                    }
                    finally
                    {
                        resultDestroy(callRes);
                    }

                    // Reuse args after clear and test scalar return getters.
                    argsClear(args);
                    argsPushInt64(args, 5);
                    var bumpRes = engineCall(engine, state.CmdFn, null, args);
                    try
                    {
                        Assert.Equal(1, resultOk(bumpRes));
                        Assert.Equal((int)MaxLingoStatus.Ok, resultStatus(bumpRes));
                        Assert.Equal((int)MaxLingoValueKind.Int64, resultRetKind(bumpRes));
                        Assert.Equal(20L, resultRetInt64(bumpRes));
                        Assert.Equal(20.0, resultRetDouble(bumpRes));
                        Assert.Equal(0, resultRetBool(bumpRes));
                        int strLen = 0;
                        var strPtr = resultRetString(bumpRes, &strLen);
                        Assert.Equal("20", Encoding.UTF8.GetString(strPtr, strLen));
                    }
                    finally
                    {
                        resultDestroy(bumpRes);
                    }

                    // Calling with a released/null handle returns InvalidArgument.
                    var invalidRes = engineCall(engine, 0, null, 0);
                    try
                    {
                        Assert.Equal(0, resultOk(invalidRes));
                        Assert.Equal((int)MaxLingoStatus.InvalidArgument, resultStatus(invalidRes));
                    }
                    finally
                    {
                        resultDestroy(invalidRes);
                    }
                }
                finally
                {
                    argsDestroy(args);
                }

                // Destroying engine releases live sessions; retained handles report released and free cleanly.
                engineDestroy(engine);
                engine = 0;
                Assert.Equal(1, fnIsReleased(state.CmdFn));
                Assert.Equal(1, fnIsReleased(state.EventFn));
                Assert.Equal(1, fnIsReleased(state.StoredFn));
            }
        }
        finally
        {
            if (state.CmdFn != 0) fnRelease(state.CmdFn);
            if (state.EventFn != 0) fnRelease(state.EventFn);
            if (state.StoredFn != 0) fnRelease(state.StoredFn);
            if (engine != 0) engineDestroy(engine);
            stateHandle.Free();
        }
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
