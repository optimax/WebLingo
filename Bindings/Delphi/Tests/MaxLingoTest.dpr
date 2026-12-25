program MaxLingoTest;

{$APPTYPE CONSOLE}

{
  End-to-end Delphi 13 Win32 / Win64 console test harness for Bindings/Delphi/MaxLingo.pas
  against the native maxlingo.dll.
  Usage: MaxLingoTest.exe <path-to-maxlingo.dll>
}

uses
  System.SysUtils,
  MaxLingo in '..\MaxLingo.pas';

var
  PassedCount: Integer = 0;
  FailedCount: Integer = 0;

procedure AssertTrue(Condition: Boolean; const TestName, Detail: string);
begin
  if Condition then
  begin
    Inc(PassedCount);
    WriteLn('[PASS] ', TestName);
  end
  else
  begin
    Inc(FailedCount);
    WriteLn('[FAIL] ', TestName, ': ', Detail);
  end;
end;

function NormalizeLF(const S: string): string;
begin
  Result := StringReplace(S, #13#10, #10, [rfReplaceAll]);
end;

procedure RunRetainedFunctionTests(const Lib: TMaxLingoLibrary);
var
  Engine, Engine2: TMaxLingoEngine;
  Res, R1, R2, R3: TMaxLingoResult;
  CmdFn, EventFn, FirstFn, SecondFn, OtherFn, StoredFn, CallerFn, DoubleFn: TMaxLingoFunction;
  InnerHandler, BadHandler, NestedFirst, NestedSecond, AsyncFn, SpinFn, OwnedFn: TMaxLingoFunction;
  Streamed, InnerErr, Script: string;
begin
  { 9. MarkPad plugin pattern: keep closure, call repeatedly across commands, global state persists, all arg/return kinds }
  Engine := Lib.CreateEngine;
  CmdFn := nil;
  EventFn := nil;
  try
    Streamed := '';
    Engine.SetOutputCallback(
      procedure(const Text: string)
      begin
        Streamed := Streamed + Text;
      end);
    Engine.RegisterFunction('__plg_cmd', 2,
      procedure(const Call: TMaxLingoCall)
      begin
        if Call.ArgKind(1) = mlkFunction then
          CmdFn := Call.ArgFunction(1);
        Call.ReturnNull;
      end);
    Engine.RegisterFunction('__plg_on', 2,
      procedure(const Call: TMaxLingoCall)
      begin
        if Call.ArgKind(1) = mlkFunction then
          EventFn := Call.ArgFunction(1);
        Call.ReturnNull;
      end);
    Engine.RegisterModule('optimax:plugin',
      'class Plugin {'#10 +
      '  command(name, fn) { __plg_cmd(name, fn); }'#10 +
      '  on(event, fn) { __plg_on(event, fn); }'#10 +
      '}'#10 +
      'export const plugin = new Plugin();');

    Script :=
      'import { writeLn } from "std:console";'#10 +
      'import { plugin } from "optimax:plugin";'#10 +
      'var count = 0;'#10 +
      'plugin.command("count", () => {'#10 +
      '  count = count + 1;'#10 +
      '  writeLn("count=" + count.toString());'#10 +
      '  return count;'#10 +
      '});'#10 +
      'plugin.on("event", (n, flag, delta, scale, label, payload) => {'#10 +
      '  count = count + delta;'#10 +
      '  return { isNull: n == null, ok: flag, count: count, scaled: scale * 2.0, label: label, k: payload["k"] };'#10 +
      '});';

    Res := Engine.Run(Script, 'plugin.maxl');
    try
      AssertTrue(Res.Ok and (CmdFn <> nil) and (EventFn <> nil) and (not CmdFn.IsReleased),
        'Retain plugin command and event closures', Res.ErrorText);
    finally
      Res.Free;
    end;

    R1 := Engine.Call(CmdFn, 'count');
    R2 := Engine.Call(CmdFn, 'count');
    R3 := Engine.Call(CmdFn, 'count');
    try
      AssertTrue(R1.Ok and R2.Ok and R3.Ok and
        (R1.ReturnValue.Kind = mlkInt64) and (R1.ReturnValue.Int64Value = 1) and
        (R2.ReturnValue.Int64Value = 2) and (R3.ReturnValue.Int64Value = 3) and
        (NormalizeLF(Streamed) = 'count=1'#10'count=2'#10'count=3'#10),
        'Stateful calls persist global count and stream output',
        Format('r1=%d r2=%d r3=%d streamed="%s"',
          [R1.ReturnValue.Int64Value, R2.ReturnValue.Int64Value, R3.ReturnValue.Int64Value, Streamed]));
    finally
      R1.Free;
      R2.Free;
      R3.Free;
    end;

    Res := Engine.Call(EventFn, [
      TMaxLingoValue.NullValue,
      TMaxLingoValue.FromBool(True),
      TMaxLingoValue.FromInt64(7),
      TMaxLingoValue.FromDouble(3.5),
      TMaxLingoValue.FromString('Hello ' + #$4E16#$754C),
      TMaxLingoValue.FromJson('{"k":99}')
    ], 'event');
    try
      AssertTrue(Res.Ok and (Res.ReturnValue.Kind = mlkMap) and
        (Pos('"isNull":true', Res.ReturnValue.JsonValue) > 0) and
        (Pos('"ok":true', Res.ReturnValue.JsonValue) > 0) and
        (Pos('"count":10', Res.ReturnValue.JsonValue) > 0) and
        (Pos('"scaled":7', Res.ReturnValue.JsonValue) > 0) and
        (Pos('"label":"Hello ' + #$4E16#$754C + '"', Res.ReturnValue.JsonValue) > 0) and
        (Pos('"k":99', Res.ReturnValue.JsonValue) > 0),
        'Call with null/bool/int64/double/string/JSON and inspect Map return value',
        Format('ok=%s kind=%d json=%s err=%s',
          [BoolToStr(Res.Ok, True), Ord(Res.ReturnValue.Kind), Res.ReturnValue.JsonValue, Res.ErrorText]));
    finally
      Res.Free;
    end;

    Engine.ReleaseFunction(CmdFn);
    Engine.ReleaseFunction(EventFn);
    AssertTrue((CmdFn <> nil) and CmdFn.IsReleased and (EventFn <> nil) and EventFn.IsReleased,
      'Released function handles report IsReleased', '');
    Res := Engine.Call(CmdFn);
    try
      AssertTrue((not Res.Ok) and (Res.Status = mlsInvalidArgument),
        'Calling released function returns InvalidArgument',
        Format('status=%d err=%s', [Ord(Res.Status), Res.ErrorText]));
    finally
      Res.Free;
    end;
  finally
    CmdFn.Free;
    EventFn.Free;
    Engine.Free;
  end;

  { 10. Bound methods, equality, ReturnFunction round-trip, and FromFunction argument }
  Engine := Lib.CreateEngine;
  FirstFn := nil;
  SecondFn := nil;
  OtherFn := nil;
  StoredFn := nil;
  CallerFn := nil;
  DoubleFn := nil;
  try
    Engine.RegisterFunction('reg', 2,
      procedure(const Call: TMaxLingoCall)
      var
        Tag: string;
      begin
        Tag := Call.ArgString(0);
        if Tag = 'first' then FirstFn := Call.ArgFunction(1)
        else if Tag = 'second' then SecondFn := Call.ArgFunction(1)
        else if Tag = 'other' then OtherFn := Call.ArgFunction(1)
        else if Tag = 'store' then StoredFn := Call.ArgFunction(1)
        else if Tag = 'caller' then CallerFn := Call.ArgFunction(1)
        else if Tag = 'double' then DoubleFn := Call.ArgFunction(1);
        Call.ReturnNull;
      end);
    Engine.RegisterFunction('get_stored', 0,
      procedure(const Call: TMaxLingoCall)
      begin
        Call.ReturnFunction(StoredFn);
      end);

    Script :=
      'import { writeLn } from "std:console";'#10 +
      'class Counter {'#10 +
      '  constructor(start) { this.value = start; }'#10 +
      '  bump(n) { this.value = this.value + n; return this.value; }'#10 +
      '}'#10 +
      'var c = new Counter(100);'#10 +
      'var f = c.bump;'#10 +
      'function triple(x) { return x * 3; }'#10 +
      'function apply(fn, v) { return fn(v); }'#10 +
      'function dbl(x) { return x * 2; }'#10 +
      'reg("first", f);'#10 +
      'reg("second", f);'#10 +
      'reg("other", triple);'#10 +
      'reg("store", triple);'#10 +
      'reg("caller", apply);'#10 +
      'reg("double", dbl);'#10 +
      'var back = get_stored();'#10 +
      'writeLn("rt=" + back(7).toString());';

    Res := Engine.Run(Script, 'bound.maxl');
    try
      AssertTrue(Res.Ok and (NormalizeLF(Res.Output) = 'rt=21'#10) and
        (FirstFn <> nil) and (SecondFn <> nil) and (OtherFn <> nil) and
        FirstFn.Equals(SecondFn) and (not FirstFn.Equals(OtherFn)),
        'Bound method equality and ReturnFunction round-trip',
        Format('ok=%s out="%s" err=%s', [BoolToStr(Res.Ok, True), Res.Output, Res.ErrorText]));
    finally
      Res.Free;
    end;

    R1 := Engine.Call(FirstFn, [TMaxLingoValue.FromInt64(5)]);
    R2 := Engine.Call(CallerFn, [TMaxLingoValue.FromFunction(DoubleFn), TMaxLingoValue.FromInt64(21)]);
    try
      AssertTrue(R1.Ok and (R1.ReturnValue.Int64Value = 105) and
        R2.Ok and (R2.ReturnValue.Int64Value = 42),
        'Bound method call and FromFunction argument',
        Format('r1=%d r2=%d err1=%s err2=%s',
          [R1.ReturnValue.Int64Value, R2.ReturnValue.Int64Value, R1.ErrorText, R2.ErrorText]));
    finally
      R1.Free;
      R2.Free;
    end;
  finally
    FirstFn.Free;
    SecondFn.Free;
    OtherFn.Free;
    StoredFn.Free;
    CallerFn.Free;
    DoubleFn.Free;
    Engine.Free;
  end;

  { 11. Re-entrant callback inside host callback + nested retain keeping heap alive }
  Engine := Lib.CreateEngine;
  InnerHandler := nil;
  BadHandler := nil;
  NestedFirst := nil;
  NestedSecond := nil;
  try
    InnerErr := '';
    Engine.RegisterFunction('on_inner', 1,
      procedure(const Call: TMaxLingoCall)
      begin
        InnerHandler := Call.ArgFunction(0);
        Call.ReturnNull;
      end);
    Engine.RegisterFunction('on_bad', 1,
      procedure(const Call: TMaxLingoCall)
      begin
        BadHandler := Call.ArgFunction(0);
        Call.ReturnNull;
      end);
    Engine.RegisterFunction('dispatch_inner', 1,
      procedure(const Call: TMaxLingoCall)
      var
        Sub: TMaxLingoResult;
      begin
        Sub := Engine.Call(InnerHandler, [TMaxLingoValue.FromInt64(Call.ArgInt64(0))], 'inner');
        try
          if not Sub.Ok then
            Call.SetError('DISPATCH', Sub.ErrorText)
          else
            Call.ReturnInt64(Sub.ReturnValue.Int64Value);
        finally
          Sub.Free;
        end;
      end);
    Engine.RegisterFunction('dispatch_bad', 0,
      procedure(const Call: TMaxLingoCall)
      var
        Sub: TMaxLingoResult;
      begin
        Sub := Engine.Call(BadHandler, 'bad');
        try
          if not Sub.Ok then
            InnerErr := Sub.ErrorText;
          Call.ReturnBool((not Sub.Ok) and (Sub.Status = mlsRuntimeError));
        finally
          Sub.Free;
        end;
      end);
    Engine.RegisterFunction('set_nested_first', 1,
      procedure(const Call: TMaxLingoCall)
      begin
        NestedFirst := Call.ArgFunction(0);
        Call.ReturnNull;
      end);
    Engine.RegisterFunction('set_nested_second', 1,
      procedure(const Call: TMaxLingoCall)
      begin
        NestedSecond := Call.ArgFunction(0);
        Call.ReturnNull;
      end);

    Script :=
      'import { writeLn } from "std:console";'#10 +
      'function recurse(n) { if (n <= 0) { return 1; } return 1 + recurse(n - 1); }'#10 +
      'on_inner(function(d) { return recurse(d); });'#10 +
      'on_bad(function() { throw new Error("boom-inside-native"); });'#10 +
      'var outerCaught = false;'#10 +
      'var got = 0;'#10 +
      'var badOk = false;'#10 +
      'try { got = dispatch_inner(60); badOk = dispatch_bad(); } catch (e) { outerCaught = true; }'#10 +
      'writeLn("got=" + got.toString() + ";bad=" + badOk.toString() + ";outer=" + outerCaught.toString());'#10 +
      'var shared = 5;'#10 +
      'set_nested_first(function() { shared = shared + 10; set_nested_second(function() { return shared * 2; }); });';

    Res := Engine.Run(Script, 'reentrant.maxl');
    try
      AssertTrue(Res.Ok and (NormalizeLF(Res.Output) = 'got=61;bad=true;outer=false'#10) and
        (Pos('boom-inside-native', InnerErr) > 0),
        'Re-entrant callback inside host callback isolates errors',
        Format('ok=%s out="%s" innerErr="%s" err=%s', [BoolToStr(Res.Ok, True), Res.Output, InnerErr, Res.ErrorText]));
    finally
      Res.Free;
    end;

    R1 := Engine.Call(NestedFirst);
    try
      AssertTrue(R1.Ok and (NestedSecond <> nil), 'Callback retains second callback', R1.ErrorText);
    finally
      R1.Free;
    end;
    NestedFirst.Release;
    R2 := Engine.Call(NestedSecond);
    try
      AssertTrue(R2.Ok and (R2.ReturnValue.Int64Value = 30),
        'Second callback keeps heap alive after first is released',
        Format('ok=%s val=%d err=%s', [BoolToStr(R2.Ok, True), R2.ReturnValue.Int64Value, R2.ErrorText]));
    finally
      R2.Free;
    end;
  finally
    InnerHandler.Free;
    BadHandler.Free;
    NestedFirst.Free;
    NestedSecond.Free;
    Engine.Free;
  end;

  { 12. Async retained callback, budgets/timeouts, run-scoped cancel, and engine destroy releasing handles }
  Engine := Lib.CreateEngine;
  AsyncFn := nil;
  SpinFn := nil;
  try
    Engine.RegisterFunction('keep2', 2,
      procedure(const Call: TMaxLingoCall)
      begin
        AsyncFn := Call.ArgFunction(0);
        SpinFn := Call.ArgFunction(1);
        Call.ReturnNull;
      end);
    Engine.RegisterFunction('cancel_now', 0,
      procedure(const Call: TMaxLingoCall)
      begin
        Engine.Cancel;
        Call.SetError('STOP', 'Cancelled by host');
      end);

    Script :=
      'async function delayedAdd(a, b) { await delay(10); return a + b; }'#10 +
      'function spin() { var i = 0; while (true) { i++; } }'#10 +
      'keep2(delayedAdd, spin);';
    Res := Engine.Run(Script, 'async.maxl');
    try
      AssertTrue(Res.Ok and (AsyncFn <> nil) and (SpinFn <> nil), 'Retain async and spin callbacks', Res.ErrorText);
    finally
      Res.Free;
    end;

    R1 := Engine.Call(AsyncFn, [TMaxLingoValue.FromInt64(19), TMaxLingoValue.FromInt64(23)]);
    try
      AssertTrue(R1.Ok and (R1.ReturnValue.Int64Value = 42),
        'Async retained callback awaits delay and returns result',
        Format('ok=%s val=%d err=%s', [BoolToStr(R1.Ok, True), R1.ReturnValue.Int64Value, R1.ErrorText]));
    finally
      R1.Free;
    end;

    Engine.SetMaxInstructions(5000);
    R1 := Engine.Call(SpinFn);
    try
      AssertTrue((not R1.Ok) and (R1.Status = mlsBudgetExceeded),
        'Retained callback enforces instruction budget',
        Format('status=%d err=%s', [Ord(R1.Status), R1.ErrorText]));
    finally
      R1.Free;
    end;
    Engine.SetMaxInstructions(0);

    Engine.SetTimeoutMs(75);
    R1 := Engine.Call(SpinFn);
    try
      AssertTrue((not R1.Ok) and (R1.Status = mlsCancelled),
        'Retained callback enforces wall-clock timeout',
        Format('status=%d err=%s', [Ord(R1.Status), R1.ErrorText]));
    finally
      R1.Free;
    end;
    Engine.SetTimeoutMs(0);

    R1 := Engine.Run('try { cancel_now(); } catch (e) {} while (true) {}', 'cancel.maxl');
    R2 := Engine.Call(AsyncFn, [TMaxLingoValue.FromInt64(2), TMaxLingoValue.FromInt64(3)]);
    try
      AssertTrue((not R1.Ok) and (R1.Status = mlsCancelled) and R2.Ok and (R2.ReturnValue.Int64Value = 5),
        'Run-scoped Cancel does not poison subsequent Call',
        Format('s1=%d ok2=%s val2=%d', [Ord(R1.Status), BoolToStr(R2.Ok, True), R2.ReturnValue.Int64Value]));
    finally
      R1.Free;
      R2.Free;
    end;
  finally
    AsyncFn.Free;
    SpinFn.Free;
    Engine.Free;
  end;

  { Engine.Free releases live sessions cleanly even if function handles are freed later }
  OwnedFn := nil;
  Engine2 := Lib.CreateEngine;
  try
    Engine2.RegisterFunction('hold', 1,
      procedure(const Call: TMaxLingoCall)
      begin
        OwnedFn := Call.ArgFunction(0);
        Call.ReturnNull;
      end);
    Res := Engine2.Run('hold(() => 123);', 'life.maxl');
    Res.Free;
    AssertTrue((OwnedFn <> nil) and (not OwnedFn.IsReleased), 'Function live before engine destroy', '');
  finally
    Engine2.Free;
  end;
  try
    AssertTrue((OwnedFn <> nil) and OwnedFn.IsReleased, 'Engine destroy releases retained session', '');
  finally
    OwnedFn.Free;
  end;
end;

procedure RunAllTests(const DllPath: string);
var
  Lib: TMaxLingoLibrary;
  Engine: TMaxLingoEngine;
  Res, CompileRes, BcRes: TMaxLingoResult;
  DocText, Streamed: string;
  Script: string;
begin
  WriteLn('Testing MaxLingo.pas (', SizeOf(Pointer) * 8, '-bit) against ', DllPath);
  Lib := TMaxLingoLibrary.Create(DllPath);
  try
    AssertTrue(Lib.AbiVersion = MAXLINGO_ABI_VERSION, 'ABI version',
      Format('got %d', [Lib.AbiVersion]));
    AssertTrue(Pos('MaxLingo ', Lib.VersionText) = 1, 'Version string',
      Format('got "%s"', [Lib.VersionText]));
    WriteLn('  Version: ', Lib.VersionText);

    Engine := Lib.CreateEngine;
    try
      { 1. Check valid script }
      Res := Engine.Check('var a = 1 + 2;', 'ok.maxl');
      try
        AssertTrue(Res.Ok and (Res.Status = mlsOk) and (Length(Res.Diagnostics) = 0),
          'Check valid', Res.ErrorText);
      finally
        Res.Free;
      end;

      { 2. Check syntax error with line/column diagnostics }
      Res := Engine.Check('var a = 1;'#10'var b = ;', 'bad.maxl');
      try
        AssertTrue((not Res.Ok) and (Res.Status = mlsCompileError) and
          (Length(Res.Diagnostics) > 0) and (Res.Diagnostics[0].Line = 2),
          'Check syntax error diagnostics',
          Format('status=%d count=%d err=%s', [Ord(Res.Status), Length(Res.Diagnostics), Res.ErrorText]));
      finally
        Res.Free;
      end;

      { 3. Run standard modules + async/await + params + output streaming }
      Streamed := '';
      Engine.SetParam('who', 'MarkPad');
      Engine.SetOutputCallback(
        procedure(const Text: string)
        begin
          Streamed := Streamed + Text;
        end);

      Script :=
        'param who;'#10 +
        'import { writeLn } from "std:console";'#10 +
        'import { sqrt, round } from "std:math";'#10 +
        'import { parse } from "std:csv";'#10 +
        'import { sha256 } from "std:crypto";'#10 +
        'async function main() {'#10 +
        '  await delay(5);'#10 +
        '  var rows = parse("k,v\nx,42", true);'#10 +
        '  writeLn(who + ":" + round(sqrt(144)).toString() + ":" + rows[0]["v"] + ":" + sha256("maxlingo").toHex().slice(0, 8));'#10 +
        '}'#10 +
        'await main();';

      Res := Engine.Run(Script, 'stdlib.maxl');
      try
        AssertTrue(Res.Ok and (NormalizeLF(Res.Output) = 'MarkPad:12:42:58eb1b85'#10),
          'Run stdlib + async + param',
          Format('ok=%s out="%s" err="%s"', [BoolToStr(Res.Ok, True), Res.Output, Res.ErrorText]));
        AssertTrue(NormalizeLF(Streamed) = 'MarkPad:12:42:58eb1b85'#10,
          'Streaming output callback',
          Format('streamed="%s"', [Streamed]));
      finally
        Res.Free;
      end;
      Engine.SetOutputCallback(nil);

      { 4. Host callbacks (primitives, UTF-8, JSON, catchable host errors) + virtual module }
      DocText := 'Hello, ' + #$4E16#$754C + '!';
      Engine.RegisterFunction('__mp_get', 0,
        procedure(const Call: TMaxLingoCall)
        begin
          Call.ReturnString(DocText);
        end);
      Engine.RegisterFunction('__mp_set', 1,
        procedure(const Call: TMaxLingoCall)
        begin
          DocText := Call.ArgString(0);
          Call.ReturnInt64(Length(DocText));
        end);
      Engine.RegisterFunction('__mp_stats', 1,
        procedure(const Call: TMaxLingoCall)
        var
          Payload: string;
        begin
          Payload := Call.ArgJson(0);
          Call.ReturnJson(Format('{"kind":%d,"input":%s,"ok":true}', [Ord(Call.ArgKind(0)), Payload]));
        end);
      Engine.RegisterFunction('__mp_boom', 1,
        procedure(const Call: TMaxLingoCall)
        begin
          raise EMaxLingoHostError.Create('MP2001', 'Boom: ' + Call.ArgString(0));
        end);
      Engine.RegisterModule('markpad:doc',
        'export function getText() { return __mp_get(); }'#10 +
        'export function setText(s) { return __mp_set(s); }'#10 +
        'export function stats(v) { return __mp_stats(v); }'#10 +
        'export function boom(m) { return __mp_boom(m); }');

      Script :=
        'import { writeLn } from "std:console";'#10 +
        'import { getText, setText, stats, boom } from "markpad:doc";'#10 +
        'var prev = getText();'#10 +
        'var len = setText(prev + " +Delphi");'#10 +
        'var info = stats([7, 8]);'#10 +
        'var err = "";'#10 +
        'try { boom("locked"); } catch (e) { err = e.code + "/" + e.message; }'#10 +
        'writeLn(prev + "|" + len.toString() + "|" + info["kind"].toString() + "|" + (info["input"][0] + info["input"][1]).toString() + "|" + err);';

      Res := Engine.Run(Script, 'host.maxl');
      try
        AssertTrue(Res.Ok and
          (NormalizeLF(Res.Output) = 'Hello, ' + #$4E16#$754C + '!|18|5|15|MP2001/Boom: locked'#10) and
          (DocText = 'Hello, ' + #$4E16#$754C + '! +Delphi'),
          'Host callbacks + virtual module + UTF-8 + JSON + error',
          Format('ok=%s out="%s" doc="%s" err="%s"', [BoolToStr(Res.Ok, True), Res.Output, DocText, Res.ErrorText]));
      finally
        Res.Free;
      end;

      { 5. Compile to WLBC bytecode + RunBytecode round-trip }
      CompileRes := Engine.Compile(
        'import { writeLn } from "std:console";'#10 +
        'var t = 0; for (var i = 1; i <= 5; i++) { t += i; } writeLn("t=" + t.toString());',
        'bc.maxl');
      try
        AssertTrue(CompileRes.Ok and (Length(CompileRes.Bytecode) > 16),
          'Compile to WLBC bytecode',
          Format('ok=%s len=%d err=%s', [BoolToStr(CompileRes.Ok, True), Length(CompileRes.Bytecode), CompileRes.ErrorText]));

        BcRes := Engine.RunBytecode(CompileRes.Bytecode);
        try
          AssertTrue(BcRes.Ok and (NormalizeLF(BcRes.Output) = 't=15'#10),
            'RunBytecode round-trip',
            Format('ok=%s out="%s" err="%s"', [BoolToStr(BcRes.Ok, True), BcRes.Output, BcRes.ErrorText]));
        finally
          BcRes.Free;
        end;
      finally
        CompileRes.Free;
      end;

      { 6. Sandbox blocks std:fs }
      Res := Engine.Check('import { readText } from "std:fs";', 'sandbox.maxl');
      try
        AssertTrue((not Res.Ok) and (Res.Status = mlsCompileError),
          'Sandbox blocks std:fs',
          Format('status=%d err=%s', [Ord(Res.Status), Res.ErrorText]));
      finally
        Res.Free;
      end;

      { 7. Instruction budget stops runaway loop }
      Engine.SetMaxInstructions(5000);
      Res := Engine.Run('var i = 0; while (true) { i++; }', 'budget.maxl');
      try
        AssertTrue((not Res.Ok) and (Res.Status = mlsBudgetExceeded),
          'Instruction budget (WL3003)',
          Format('status=%d err=%s', [Ord(Res.Status), Res.ErrorText]));
      finally
        Res.Free;
      end;
      Engine.SetMaxInstructions(0);

      { 8. Wall-clock timeout cancels runaway loop }
      Engine.SetTimeoutMs(75);
      Res := Engine.Run('var i = 0; while (true) { i++; }', 'timeout.maxl');
      try
        AssertTrue((not Res.Ok) and (Res.Status = mlsCancelled),
          'Wall-clock timeout (WL3004)',
          Format('status=%d err=%s', [Ord(Res.Status), Res.ErrorText]));
      finally
        Res.Free;
      end;
      Engine.SetTimeoutMs(0);
    finally
      Engine.Free;
    end;

    RunRetainedFunctionTests(Lib);
  finally
    Lib.Free;
  end;
end;

var
  DllPath: string;
begin
  try
    if ParamCount >= 1 then
      DllPath := ParamStr(1)
    else
      DllPath := MAXLINGO_DEFAULT_DLL;
    RunAllTests(DllPath);
    WriteLn;
    WriteLn(Format('Summary (%d-bit): %d passed, %d failed.', [SizeOf(Pointer) * 8, PassedCount, FailedCount]));
    if FailedCount > 0 then
      ExitCode := 1
    else
      ExitCode := 0;
  except
    on E: Exception do
    begin
      WriteLn('[ERROR] ', E.ClassName, ': ', E.Message);
      ExitCode := 2;
    end;
  end;
end.
