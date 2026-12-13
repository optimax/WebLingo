program MaxLingoTest;

{$APPTYPE CONSOLE}

{
  End-to-end Delphi 13 Win32 / Win64 console test harness for Bindings/Delphi/MaxLingo.pas
  against the NativeAOT maxlingo.dll.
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
