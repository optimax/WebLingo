unit MaxLingo;

{
  Thin Delphi 13+ (Win32 and Win64) wrapper over the MaxLingo/WebLingo
  native C-ABI shared library (maxlingo.dll).
  See Documents/maxlingo-embedding-abi.md and Bindings/C/maxlingo.h.
}

interface

uses
  System.SysUtils,
  System.Generics.Collections,
  Winapi.Windows;

const
  MAXLINGO_ABI_VERSION = 2;
  MAXLINGO_DEFAULT_DLL = 'maxlingo.dll';

type
  PMaxLingoEngineHandle = Pointer;
  PMaxLingoResultHandle = Pointer;
  PMaxLingoCallHandle = Pointer;
  PMaxLingoFunctionHandle = Pointer;
  PMaxLingoArgsHandle = Pointer;

  TMaxLingoStatus = (
    mlsOk = 0,
    mlsCompileError = 1,
    mlsRuntimeError = 2,
    mlsBudgetExceeded = 3,
    mlsCancelled = 4,
    mlsInvalidArgument = 5
  );

  TMaxLingoValueKind = (
    mlkNull = 0,
    mlkBool = 1,
    mlkInt64 = 2,
    mlkDouble = 3,
    mlkString = 4,
    mlkArray = 5,
    mlkMap = 6,
    mlkOther = 7,
    mlkFunction = 8
  );

  TMaxLingoOutputCallback = procedure(
    TextUtf8: PAnsiChar;
    ByteLen: Int32;
    UserData: Pointer); cdecl;

  TMaxLingoHostCallback = function(
    Call: PMaxLingoCallHandle;
    UserData: Pointer): Int32; cdecl;

  { Raw C-ABI function pointer types }
  TMaxLingoAbiVersionFn = function: Int32; cdecl;
  TMaxLingoVersionFn = function: PAnsiChar; cdecl;
  TMaxLingoEngineCreateFn = function: PMaxLingoEngineHandle; cdecl;
  TMaxLingoEngineDestroyFn = procedure(Engine: PMaxLingoEngineHandle); cdecl;
  TMaxLingoEngineSetMaxInstructionsFn = procedure(Engine: PMaxLingoEngineHandle; MaxInstructions: Int64); cdecl;
  TMaxLingoEngineSetMaxCallDepthFn = procedure(Engine: PMaxLingoEngineHandle; MaxDepth: Int32); cdecl;
  TMaxLingoEngineSetMaxHeapUnitsFn = procedure(Engine: PMaxLingoEngineHandle; MaxHeapUnits: Int64); cdecl;
  TMaxLingoEngineSetTimeoutMsFn = procedure(Engine: PMaxLingoEngineHandle; TimeoutMs: Int32); cdecl;
  TMaxLingoEngineCancelFn = procedure(Engine: PMaxLingoEngineHandle); cdecl;
  TMaxLingoEngineSetOutputCallbackFn = procedure(
    Engine: PMaxLingoEngineHandle;
    Callback: TMaxLingoOutputCallback;
    UserData: Pointer); cdecl;
  TMaxLingoEngineSetParamFn = function(
    Engine: PMaxLingoEngineHandle;
    NameUtf8: PAnsiChar;
    ValueUtf8: PAnsiChar;
    ValueLen: Int32): Int32; cdecl;
  TMaxLingoEngineClearParamsFn = procedure(Engine: PMaxLingoEngineHandle); cdecl;
  TMaxLingoEngineRegisterModuleFn = function(
    Engine: PMaxLingoEngineHandle;
    ModuleNameUtf8: PAnsiChar;
    SourceUtf8: PAnsiChar;
    SourceLen: Int32): Int32; cdecl;
  TMaxLingoEngineRegisterFunctionFn = function(
    Engine: PMaxLingoEngineHandle;
    NameUtf8: PAnsiChar;
    Arity: Int32;
    Fn: TMaxLingoHostCallback;
    UserData: Pointer): Int32; cdecl;
  TMaxLingoSourceOpFn = function(
    Engine: PMaxLingoEngineHandle;
    SourceUtf8: PAnsiChar;
    SourceLen: Int32;
    FileNameUtf8: PAnsiChar): PMaxLingoResultHandle; cdecl;
  TMaxLingoRunBytecodeFn = function(
    Engine: PMaxLingoEngineHandle;
    Bytes: PByte;
    ByteLen: Int32): PMaxLingoResultHandle; cdecl;
  TMaxLingoFunctionReleaseFn = procedure(Fn: PMaxLingoFunctionHandle); cdecl;
  TMaxLingoFunctionIntFn = function(Fn: PMaxLingoFunctionHandle): Int32; cdecl;
  TMaxLingoFunctionEqualsFn = function(A, B: PMaxLingoFunctionHandle): Int32; cdecl;
  TMaxLingoArgsCreateFn = function: PMaxLingoArgsHandle; cdecl;
  TMaxLingoArgsDestroyFn = procedure(Args: PMaxLingoArgsHandle); cdecl;
  TMaxLingoArgsClearFn = procedure(Args: PMaxLingoArgsHandle); cdecl;
  TMaxLingoArgsPushNullFn = procedure(Args: PMaxLingoArgsHandle); cdecl;
  TMaxLingoArgsPushBoolFn = procedure(Args: PMaxLingoArgsHandle; Value: Int32); cdecl;
  TMaxLingoArgsPushInt64Fn = procedure(Args: PMaxLingoArgsHandle; Value: Int64); cdecl;
  TMaxLingoArgsPushDoubleFn = procedure(Args: PMaxLingoArgsHandle; Value: Double); cdecl;
  TMaxLingoArgsPushUtf8Fn = function(Args: PMaxLingoArgsHandle; Utf8: PAnsiChar; ByteLen: Int32): Int32; cdecl;
  TMaxLingoArgsPushFunctionFn = function(Args: PMaxLingoArgsHandle; Fn: PMaxLingoFunctionHandle): Int32; cdecl;
  TMaxLingoEngineCallFn = function(
    Engine: PMaxLingoEngineHandle;
    Fn: PMaxLingoFunctionHandle;
    NameUtf8: PAnsiChar;
    Args: PMaxLingoArgsHandle): PMaxLingoResultHandle; cdecl;
  TMaxLingoResultDestroyFn = procedure(ResultHandle: PMaxLingoResultHandle); cdecl;
  TMaxLingoResultIntFn = function(ResultHandle: PMaxLingoResultHandle): Int32; cdecl;
  TMaxLingoResultInt64Fn = function(ResultHandle: PMaxLingoResultHandle): Int64; cdecl;
  TMaxLingoResultDoubleFn = function(ResultHandle: PMaxLingoResultHandle): Double; cdecl;
  TMaxLingoResultUtf8Fn = function(ResultHandle: PMaxLingoResultHandle; OutLen: PInteger): PAnsiChar; cdecl;
  TMaxLingoResultBytesFn = function(ResultHandle: PMaxLingoResultHandle; OutLen: PInteger): PByte; cdecl;
  TMaxLingoResultDiagStrFn = function(ResultHandle: PMaxLingoResultHandle; Index: Int32): PAnsiChar; cdecl;
  TMaxLingoResultDiagIntFn = function(ResultHandle: PMaxLingoResultHandle; Index: Int32): Int32; cdecl;
  TMaxLingoCallArgCountFn = function(Call: PMaxLingoCallHandle): Int32; cdecl;
  TMaxLingoCallArgInt32Fn = function(Call: PMaxLingoCallHandle; Index: Int32): Int32; cdecl;
  TMaxLingoCallArgInt64Fn = function(Call: PMaxLingoCallHandle; Index: Int32): Int64; cdecl;
  TMaxLingoCallArgDoubleFn = function(Call: PMaxLingoCallHandle; Index: Int32): Double; cdecl;
  TMaxLingoCallArgUtf8Fn = function(Call: PMaxLingoCallHandle; Index: Int32; OutLen: PInteger): PAnsiChar; cdecl;
  TMaxLingoCallArgFunctionFn = function(Call: PMaxLingoCallHandle; Index: Int32): PMaxLingoFunctionHandle; cdecl;
  TMaxLingoCallReturnNullFn = procedure(Call: PMaxLingoCallHandle); cdecl;
  TMaxLingoCallReturnBoolFn = procedure(Call: PMaxLingoCallHandle; Value: Int32); cdecl;
  TMaxLingoCallReturnInt64Fn = procedure(Call: PMaxLingoCallHandle; Value: Int64); cdecl;
  TMaxLingoCallReturnDoubleFn = procedure(Call: PMaxLingoCallHandle; Value: Double); cdecl;
  TMaxLingoCallReturnUtf8Fn = function(Call: PMaxLingoCallHandle; Utf8: PAnsiChar; ByteLen: Int32): Int32; cdecl;
  TMaxLingoCallReturnFunctionFn = function(Call: PMaxLingoCallHandle; Fn: PMaxLingoFunctionHandle): Int32; cdecl;
  TMaxLingoCallSetErrorFn = procedure(Call: PMaxLingoCallHandle; CodeUtf8: PAnsiChar; MessageUtf8: PAnsiChar); cdecl;

  EMaxLingoError = class(Exception);
  EMaxLingoLoadError = class(EMaxLingoError);

  EMaxLingoHostError = class(EMaxLingoError)
  private
    FCode: string;
  public
    constructor Create(const ACode, AMessage: string);
    property Code: string read FCode;
  end;

  TMaxLingoLibrary = class;

  TMaxLingoFunction = class
  private
    FLib: TMaxLingoLibrary;
    FHandle: PMaxLingoFunctionHandle;
  public
    constructor Create(const ALib: TMaxLingoLibrary; const AHandle: PMaxLingoFunctionHandle);
    destructor Destroy; override;
    procedure Release;
    function IsReleased: Boolean;
    function Equals(Obj: TObject): Boolean; override;
    property Handle: PMaxLingoFunctionHandle read FHandle;
  end;

  TMaxLingoValue = record
    Kind: TMaxLingoValueKind;
    BoolValue: Boolean;
    Int64Value: Int64;
    DoubleValue: Double;
    StringValue: string;
    JsonValue: string;
    FunctionValue: TMaxLingoFunction;
    IsJsonPayload: Boolean;
    class function NullValue: TMaxLingoValue; static;
    class function FromBool(Value: Boolean): TMaxLingoValue; static;
    class function FromInt64(Value: Int64): TMaxLingoValue; static;
    class function FromDouble(Value: Double): TMaxLingoValue; static;
    class function FromString(const Value: string): TMaxLingoValue; static;
    class function FromJson(const Json: string): TMaxLingoValue; static;
    class function FromFunction(const Func: TMaxLingoFunction): TMaxLingoValue; static;
  end;

  TMaxLingoDiagnostic = record
    Code: string;
    Message: string;
    Line: Integer;
    Column: Integer;
  end;

  TMaxLingoResult = class
  private
    FOk: Boolean;
    FStatus: TMaxLingoStatus;
    FOutput: string;
    FErrorText: string;
    FBytecode: TBytes;
    FDiagnostics: TArray<TMaxLingoDiagnostic>;
    FReturnValue: TMaxLingoValue;
  public
    property Ok: Boolean read FOk;
    property Status: TMaxLingoStatus read FStatus;
    property Output: string read FOutput;
    property ErrorText: string read FErrorText;
    property Bytecode: TBytes read FBytecode;
    property Diagnostics: TArray<TMaxLingoDiagnostic> read FDiagnostics;
    property ReturnValue: TMaxLingoValue read FReturnValue;
  end;

  TMaxLingoCall = class
  private
    FLib: TMaxLingoLibrary;
    FHandle: PMaxLingoCallHandle;
    FHasError: Boolean;
  public
    constructor Create(const ALib: TMaxLingoLibrary; const AHandle: PMaxLingoCallHandle);
    function ArgCount: Integer;
    function ArgKind(Index: Integer): TMaxLingoValueKind;
    function ArgBool(Index: Integer): Boolean;
    function ArgInt64(Index: Integer): Int64;
    function ArgDouble(Index: Integer): Double;
    function ArgString(Index: Integer): string;
    function ArgJson(Index: Integer): string;
    function ArgFunction(Index: Integer): TMaxLingoFunction;
    procedure ReturnNull;
    procedure ReturnBool(Value: Boolean);
    procedure ReturnInt64(Value: Int64);
    procedure ReturnDouble(Value: Double);
    function ReturnString(const Value: string): Boolean;
    function ReturnJson(const Json: string): Boolean;
    function ReturnFunction(const Func: TMaxLingoFunction): Boolean;
    procedure SetError(const Code, Message: string);
    property HasError: Boolean read FHasError;
  end;

  TMaxLingoHostProc = reference to procedure(const Call: TMaxLingoCall);
  TMaxLingoOutputProc = reference to procedure(const Text: string);

  TMaxLingoEngine = class
  private type
    THostSlot = class
      Lib: TMaxLingoLibrary;
      Proc: TMaxLingoHostProc;
    end;
    TOutputSlot = class
      Proc: TMaxLingoOutputProc;
    end;
  private
    FLib: TMaxLingoLibrary;
    FHandle: PMaxLingoEngineHandle;
    FHostSlots: TObjectDictionary<string, THostSlot>;
    FOutputSlot: TOutputSlot;
    function MaterializeResult(const ResultHandle: PMaxLingoResultHandle): TMaxLingoResult;
    function RunSourceOp(const Op: TMaxLingoSourceOpFn; const Source, FileName: string): TMaxLingoResult;
  public
    constructor Create(const ALib: TMaxLingoLibrary);
    destructor Destroy; override;
    procedure SetMaxInstructions(MaxInstructions: Int64);
    procedure SetMaxCallDepth(MaxDepth: Integer);
    procedure SetMaxHeapUnits(MaxHeapUnits: Int64);
    procedure SetTimeoutMs(TimeoutMs: Integer);
    procedure Cancel;
    procedure SetOutputCallback(const Callback: TMaxLingoOutputProc);
    procedure SetParam(const Name, Value: string);
    procedure ClearParams;
    procedure RegisterModule(const ModuleName, Source: string);
    procedure RegisterFunction(const Name: string; Arity: Integer; const Callback: TMaxLingoHostProc);
    function Check(const Source: string; const FileName: string = 'script.maxl'): TMaxLingoResult;
    function Compile(const Source: string; const FileName: string = 'script.maxl'): TMaxLingoResult;
    function Run(const Source: string; const FileName: string = 'script.maxl'): TMaxLingoResult;
    function RunBytecode(const Bytecode: TBytes): TMaxLingoResult;
    function Call(const Func: TMaxLingoFunction; const Args: array of TMaxLingoValue;
      const Name: string = '<callback>'): TMaxLingoResult; overload;
    function Call(const Func: TMaxLingoFunction; const Name: string = '<callback>'): TMaxLingoResult; overload;
    procedure ReleaseFunction(const Func: TMaxLingoFunction);
    property Handle: PMaxLingoEngineHandle read FHandle;
  end;

  TMaxLingoLibrary = class
  private
    FDllHandle: HMODULE;
    FDllPath: string;
    FAbiVersion: Integer;
    FVersion: string;
    function LoadSymbol(const Name: AnsiString): Pointer;
  public
    abi_version: TMaxLingoAbiVersionFn;
    version: TMaxLingoVersionFn;
    engine_create: TMaxLingoEngineCreateFn;
    engine_destroy: TMaxLingoEngineDestroyFn;
    engine_set_max_instructions: TMaxLingoEngineSetMaxInstructionsFn;
    engine_set_max_call_depth: TMaxLingoEngineSetMaxCallDepthFn;
    engine_set_max_heap_units: TMaxLingoEngineSetMaxHeapUnitsFn;
    engine_set_timeout_ms: TMaxLingoEngineSetTimeoutMsFn;
    engine_cancel: TMaxLingoEngineCancelFn;
    engine_set_output_callback: TMaxLingoEngineSetOutputCallbackFn;
    engine_set_param: TMaxLingoEngineSetParamFn;
    engine_clear_params: TMaxLingoEngineClearParamsFn;
    engine_register_module: TMaxLingoEngineRegisterModuleFn;
    engine_register_function: TMaxLingoEngineRegisterFunctionFn;
    check: TMaxLingoSourceOpFn;
    compile: TMaxLingoSourceOpFn;
    run: TMaxLingoSourceOpFn;
    run_bytecode: TMaxLingoRunBytecodeFn;
    function_release: TMaxLingoFunctionReleaseFn;
    function_is_released: TMaxLingoFunctionIntFn;
    function_equals: TMaxLingoFunctionEqualsFn;
    args_create: TMaxLingoArgsCreateFn;
    args_destroy: TMaxLingoArgsDestroyFn;
    args_clear: TMaxLingoArgsClearFn;
    args_push_null: TMaxLingoArgsPushNullFn;
    args_push_bool: TMaxLingoArgsPushBoolFn;
    args_push_int64: TMaxLingoArgsPushInt64Fn;
    args_push_double: TMaxLingoArgsPushDoubleFn;
    args_push_string: TMaxLingoArgsPushUtf8Fn;
    args_push_json: TMaxLingoArgsPushUtf8Fn;
    args_push_function: TMaxLingoArgsPushFunctionFn;
    engine_call: TMaxLingoEngineCallFn;
    result_destroy: TMaxLingoResultDestroyFn;
    result_ok: TMaxLingoResultIntFn;
    result_status: TMaxLingoResultIntFn;
    result_output: TMaxLingoResultUtf8Fn;
    result_error_text: TMaxLingoResultUtf8Fn;
    result_bytecode: TMaxLingoResultBytesFn;
    result_diagnostic_count: TMaxLingoResultIntFn;
    result_diagnostic_code: TMaxLingoResultDiagStrFn;
    result_diagnostic_message: TMaxLingoResultDiagStrFn;
    result_diagnostic_line: TMaxLingoResultDiagIntFn;
    result_diagnostic_column: TMaxLingoResultDiagIntFn;
    result_return_kind: TMaxLingoResultIntFn;
    result_return_bool: TMaxLingoResultIntFn;
    result_return_int64: TMaxLingoResultInt64Fn;
    result_return_double: TMaxLingoResultDoubleFn;
    result_return_string: TMaxLingoResultUtf8Fn;
    result_return_json: TMaxLingoResultUtf8Fn;
    call_arg_count: TMaxLingoCallArgCountFn;
    call_arg_kind: TMaxLingoCallArgInt32Fn;
    call_arg_bool: TMaxLingoCallArgInt32Fn;
    call_arg_int64: TMaxLingoCallArgInt64Fn;
    call_arg_double: TMaxLingoCallArgDoubleFn;
    call_arg_string: TMaxLingoCallArgUtf8Fn;
    call_arg_json: TMaxLingoCallArgUtf8Fn;
    call_arg_function: TMaxLingoCallArgFunctionFn;
    call_return_null: TMaxLingoCallReturnNullFn;
    call_return_bool: TMaxLingoCallReturnBoolFn;
    call_return_int64: TMaxLingoCallReturnInt64Fn;
    call_return_double: TMaxLingoCallReturnDoubleFn;
    call_return_string: TMaxLingoCallReturnUtf8Fn;
    call_return_json: TMaxLingoCallReturnUtf8Fn;
    call_return_function: TMaxLingoCallReturnFunctionFn;
    call_set_error: TMaxLingoCallSetErrorFn;

    constructor Create(const ADllPath: string = '');
    destructor Destroy; override;
    function CreateEngine: TMaxLingoEngine;
    property DllPath: string read FDllPath;
    property AbiVersion: Integer read FAbiVersion;
    property VersionText: string read FVersion;
  end;

implementation

function ReadUtf8(const Ptr: PAnsiChar; const ByteLen: Integer): string;
var
  Bytes: TBytes;
begin
  if (Ptr = nil) or (ByteLen <= 0) then
    Exit('');
  SetLength(Bytes, ByteLen);
  Move(Ptr^, Bytes[0], ByteLen);
  Result := TEncoding.UTF8.GetString(Bytes);
end;

function ReadUtf8Z(const Ptr: PAnsiChar): string;
begin
  if Ptr = nil then
    Exit('');
  Result := UTF8ToString(Ptr);
end;

function ToStatus(const Raw: Int32): TMaxLingoStatus;
begin
  if (Raw >= Ord(Low(TMaxLingoStatus))) and (Raw <= Ord(High(TMaxLingoStatus))) then
    Result := TMaxLingoStatus(Raw)
  else
    Result := mlsInvalidArgument;
end;

function ToValueKind(const Raw: Int32): TMaxLingoValueKind;
begin
  if (Raw >= Ord(Low(TMaxLingoValueKind))) and (Raw <= Ord(High(TMaxLingoValueKind))) then
    Result := TMaxLingoValueKind(Raw)
  else
    Result := mlkOther;
end;

procedure OutputCallbackTrampoline(TextUtf8: PAnsiChar; ByteLen: Int32; UserData: Pointer); cdecl;
var
  Slot: TMaxLingoEngine.TOutputSlot;
begin
  if UserData = nil then
    Exit;
  Slot := TMaxLingoEngine.TOutputSlot(UserData);
  if Assigned(Slot.Proc) then
  begin
    try
      Slot.Proc(ReadUtf8(TextUtf8, ByteLen));
    except
      { Never let a Delphi exception unwind across the C ABI boundary. }
    end;
  end;
end;

function HostCallbackTrampoline(CallHandle: PMaxLingoCallHandle; UserData: Pointer): Int32; cdecl;
var
  Slot: TMaxLingoEngine.THostSlot;
  Call: TMaxLingoCall;
  CodeUtf8, MsgUtf8: UTF8String;
begin
  if UserData = nil then
    Exit(1);
  Slot := TMaxLingoEngine.THostSlot(UserData);
  Call := TMaxLingoCall.Create(Slot.Lib, CallHandle);
  try
    try
      if Assigned(Slot.Proc) then
        Slot.Proc(Call);
      if Call.HasError then
        Result := 1
      else
        Result := 0;
    except
      on E: EMaxLingoHostError do
      begin
        CodeUtf8 := UTF8String(E.Code);
        MsgUtf8 := UTF8String(E.Message);
        Slot.Lib.call_set_error(CallHandle, PAnsiChar(CodeUtf8), PAnsiChar(MsgUtf8));
        Result := 1;
      end;
      on E: Exception do
      begin
        CodeUtf8 := UTF8String('WL3001');
        MsgUtf8 := UTF8String(E.Message);
        Slot.Lib.call_set_error(CallHandle, PAnsiChar(CodeUtf8), PAnsiChar(MsgUtf8));
        Result := 1;
      end;
    end;
  finally
    Call.Free;
  end;
end;

{ EMaxLingoHostError }

constructor EMaxLingoHostError.Create(const ACode, AMessage: string);
begin
  inherited Create(AMessage);
  FCode := ACode;
end;

{ TMaxLingoFunction }

constructor TMaxLingoFunction.Create(const ALib: TMaxLingoLibrary; const AHandle: PMaxLingoFunctionHandle);
begin
  inherited Create;
  FLib := ALib;
  FHandle := AHandle;
end;

destructor TMaxLingoFunction.Destroy;
begin
  Release;
  inherited;
end;

procedure TMaxLingoFunction.Release;
begin
  if FHandle <> nil then
  begin
    FLib.function_release(FHandle);
    FHandle := nil;
  end;
end;

function TMaxLingoFunction.IsReleased: Boolean;
begin
  Result := (FHandle = nil) or (FLib.function_is_released(FHandle) <> 0);
end;

function TMaxLingoFunction.Equals(Obj: TObject): Boolean;
var
  Other: TMaxLingoFunction;
begin
  if not (Obj is TMaxLingoFunction) then
    Exit(False);
  Other := TMaxLingoFunction(Obj);
  if (FHandle = nil) or (Other.FHandle = nil) then
    Exit(False);
  Result := FLib.function_equals(FHandle, Other.FHandle) <> 0;
end;

{ TMaxLingoValue }

class function TMaxLingoValue.NullValue: TMaxLingoValue;
begin
  Result := Default(TMaxLingoValue);
  Result.Kind := mlkNull;
  Result.StringValue := 'null';
  Result.JsonValue := 'null';
end;

class function TMaxLingoValue.FromBool(Value: Boolean): TMaxLingoValue;
begin
  Result := Default(TMaxLingoValue);
  Result.Kind := mlkBool;
  Result.BoolValue := Value;
  Result.Int64Value := Ord(Value);
  if Value then
  begin
    Result.StringValue := 'true';
    Result.JsonValue := 'true';
  end
  else
  begin
    Result.StringValue := 'false';
    Result.JsonValue := 'false';
  end;
end;

class function TMaxLingoValue.FromInt64(Value: Int64): TMaxLingoValue;
begin
  Result := Default(TMaxLingoValue);
  Result.Kind := mlkInt64;
  Result.Int64Value := Value;
  Result.DoubleValue := Value;
  Result.StringValue := IntToStr(Value);
  Result.JsonValue := Result.StringValue;
end;

class function TMaxLingoValue.FromDouble(Value: Double): TMaxLingoValue;
begin
  Result := Default(TMaxLingoValue);
  Result.Kind := mlkDouble;
  Result.DoubleValue := Value;
  Result.StringValue := FloatToStr(Value, TFormatSettings.Invariant);
  Result.JsonValue := Result.StringValue;
end;

class function TMaxLingoValue.FromString(const Value: string): TMaxLingoValue;
begin
  Result := Default(TMaxLingoValue);
  Result.Kind := mlkString;
  Result.StringValue := Value;
end;

class function TMaxLingoValue.FromJson(const Json: string): TMaxLingoValue;
begin
  Result := Default(TMaxLingoValue);
  Result.Kind := mlkOther;
  Result.StringValue := Json;
  Result.JsonValue := Json;
  Result.IsJsonPayload := True;
end;

class function TMaxLingoValue.FromFunction(const Func: TMaxLingoFunction): TMaxLingoValue;
begin
  Result := Default(TMaxLingoValue);
  Result.Kind := mlkFunction;
  Result.StringValue := 'function';
  Result.JsonValue := '"function"';
  Result.FunctionValue := Func;
end;

{ TMaxLingoCall }

constructor TMaxLingoCall.Create(const ALib: TMaxLingoLibrary; const AHandle: PMaxLingoCallHandle);
begin
  inherited Create;
  FLib := ALib;
  FHandle := AHandle;
  FHasError := False;
end;

function TMaxLingoCall.ArgCount: Integer;
begin
  Result := FLib.call_arg_count(FHandle);
end;

function TMaxLingoCall.ArgKind(Index: Integer): TMaxLingoValueKind;
begin
  Result := ToValueKind(FLib.call_arg_kind(FHandle, Index));
end;

function TMaxLingoCall.ArgBool(Index: Integer): Boolean;
begin
  Result := FLib.call_arg_bool(FHandle, Index) <> 0;
end;

function TMaxLingoCall.ArgInt64(Index: Integer): Int64;
begin
  Result := FLib.call_arg_int64(FHandle, Index);
end;

function TMaxLingoCall.ArgDouble(Index: Integer): Double;
begin
  Result := FLib.call_arg_double(FHandle, Index);
end;

function TMaxLingoCall.ArgString(Index: Integer): string;
var
  Len: Integer;
  Ptr: PAnsiChar;
begin
  Len := 0;
  Ptr := FLib.call_arg_string(FHandle, Index, @Len);
  Result := ReadUtf8(Ptr, Len);
end;

function TMaxLingoCall.ArgJson(Index: Integer): string;
var
  Len: Integer;
  Ptr: PAnsiChar;
begin
  Len := 0;
  Ptr := FLib.call_arg_json(FHandle, Index, @Len);
  Result := ReadUtf8(Ptr, Len);
end;

function TMaxLingoCall.ArgFunction(Index: Integer): TMaxLingoFunction;
var
  FnHandle: PMaxLingoFunctionHandle;
begin
  FnHandle := FLib.call_arg_function(FHandle, Index);
  if FnHandle = nil then
    Result := nil
  else
    Result := TMaxLingoFunction.Create(FLib, FnHandle);
end;

procedure TMaxLingoCall.ReturnNull;
begin
  FLib.call_return_null(FHandle);
end;

procedure TMaxLingoCall.ReturnBool(Value: Boolean);
begin
  FLib.call_return_bool(FHandle, Ord(Value));
end;

procedure TMaxLingoCall.ReturnInt64(Value: Int64);
begin
  FLib.call_return_int64(FHandle, Value);
end;

procedure TMaxLingoCall.ReturnDouble(Value: Double);
begin
  FLib.call_return_double(FHandle, Value);
end;

function TMaxLingoCall.ReturnString(const Value: string): Boolean;
var
  U: UTF8String;
begin
  U := UTF8String(Value);
  Result := FLib.call_return_string(FHandle, PAnsiChar(U), Length(U)) <> 0;
  if not Result then
    FHasError := True;
end;

function TMaxLingoCall.ReturnJson(const Json: string): Boolean;
var
  U: UTF8String;
begin
  U := UTF8String(Json);
  Result := FLib.call_return_json(FHandle, PAnsiChar(U), Length(U)) <> 0;
  if not Result then
    FHasError := True;
end;

function TMaxLingoCall.ReturnFunction(const Func: TMaxLingoFunction): Boolean;
var
  FnHandle: PMaxLingoFunctionHandle;
begin
  if Func <> nil then
    FnHandle := Func.Handle
  else
    FnHandle := nil;
  Result := FLib.call_return_function(FHandle, FnHandle) <> 0;
  if not Result then
    FHasError := True;
end;

procedure TMaxLingoCall.SetError(const Code, Message: string);
var
  CodeUtf8, MsgUtf8: UTF8String;
begin
  CodeUtf8 := UTF8String(Code);
  MsgUtf8 := UTF8String(Message);
  FLib.call_set_error(FHandle, PAnsiChar(CodeUtf8), PAnsiChar(MsgUtf8));
  FHasError := True;
end;

{ TMaxLingoEngine }

constructor TMaxLingoEngine.Create(const ALib: TMaxLingoLibrary);
begin
  inherited Create;
  if ALib = nil then
    raise EMaxLingoError.Create('MaxLingo library instance is nil.');
  FLib := ALib;
  FHostSlots := TObjectDictionary<string, THostSlot>.Create([doOwnsValues]);
  FOutputSlot := TOutputSlot.Create;
  FHandle := FLib.engine_create();
  if FHandle = nil then
    raise EMaxLingoError.Create('maxlingo_engine_create failed.');
end;

destructor TMaxLingoEngine.Destroy;
begin
  if FHandle <> nil then
  begin
    FLib.engine_set_output_callback(FHandle, nil, nil);
    FLib.engine_destroy(FHandle);
    FHandle := nil;
  end;
  FOutputSlot.Free;
  FHostSlots.Free;
  inherited;
end;

procedure TMaxLingoEngine.SetMaxInstructions(MaxInstructions: Int64);
begin
  FLib.engine_set_max_instructions(FHandle, MaxInstructions);
end;

procedure TMaxLingoEngine.SetMaxCallDepth(MaxDepth: Integer);
begin
  FLib.engine_set_max_call_depth(FHandle, MaxDepth);
end;

procedure TMaxLingoEngine.SetMaxHeapUnits(MaxHeapUnits: Int64);
begin
  FLib.engine_set_max_heap_units(FHandle, MaxHeapUnits);
end;

procedure TMaxLingoEngine.SetTimeoutMs(TimeoutMs: Integer);
begin
  FLib.engine_set_timeout_ms(FHandle, TimeoutMs);
end;

procedure TMaxLingoEngine.Cancel;
begin
  FLib.engine_cancel(FHandle);
end;

procedure TMaxLingoEngine.SetOutputCallback(const Callback: TMaxLingoOutputProc);
begin
  FOutputSlot.Proc := Callback;
  if Assigned(Callback) then
    FLib.engine_set_output_callback(FHandle, @OutputCallbackTrampoline, Pointer(FOutputSlot))
  else
    FLib.engine_set_output_callback(FHandle, nil, nil);
end;

procedure TMaxLingoEngine.SetParam(const Name, Value: string);
var
  NameUtf8, ValueUtf8: UTF8String;
begin
  NameUtf8 := UTF8String(Name);
  ValueUtf8 := UTF8String(Value);
  if FLib.engine_set_param(FHandle, PAnsiChar(NameUtf8), PAnsiChar(ValueUtf8), Length(ValueUtf8)) = 0 then
    raise EMaxLingoError.CreateFmt('Failed to set MaxLingo parameter "%s".', [Name]);
end;

procedure TMaxLingoEngine.ClearParams;
begin
  FLib.engine_clear_params(FHandle);
end;

procedure TMaxLingoEngine.RegisterModule(const ModuleName, Source: string);
var
  NameUtf8, SourceUtf8: UTF8String;
begin
  NameUtf8 := UTF8String(ModuleName);
  SourceUtf8 := UTF8String(Source);
  if FLib.engine_register_module(FHandle, PAnsiChar(NameUtf8), PAnsiChar(SourceUtf8), Length(SourceUtf8)) = 0 then
    raise EMaxLingoError.CreateFmt('Failed to register MaxLingo module "%s".', [ModuleName]);
end;

procedure TMaxLingoEngine.RegisterFunction(const Name: string; Arity: Integer; const Callback: TMaxLingoHostProc);
var
  NameUtf8: UTF8String;
  Slot: THostSlot;
begin
  if not Assigned(Callback) then
    raise EMaxLingoError.CreateFmt('Callback for host function "%s" must not be nil.', [Name]);
  Slot := THostSlot.Create;
  Slot.Lib := FLib;
  Slot.Proc := Callback;
  NameUtf8 := UTF8String(Name);
  if FLib.engine_register_function(FHandle, PAnsiChar(NameUtf8), Arity, @HostCallbackTrampoline, Pointer(Slot)) = 0 then
  begin
    Slot.Free;
    raise EMaxLingoError.CreateFmt('Failed to register MaxLingo host function "%s" (arity %d).', [Name, Arity]);
  end;
  FHostSlots.AddOrSetValue(Name, Slot);
end;

function TMaxLingoEngine.MaterializeResult(const ResultHandle: PMaxLingoResultHandle): TMaxLingoResult;
var
  Len, Count, I: Integer;
  TextPtr: PAnsiChar;
  BytesPtr: PByte;
begin
  if ResultHandle = nil then
    raise EMaxLingoError.Create('MaxLingo operation returned a nil result handle.');
  Result := TMaxLingoResult.Create;
  try
    try
      Result.FOk := FLib.result_ok(ResultHandle) <> 0;
      Result.FStatus := ToStatus(FLib.result_status(ResultHandle));

      Len := 0;
      TextPtr := FLib.result_output(ResultHandle, @Len);
      Result.FOutput := ReadUtf8(TextPtr, Len);

      Len := 0;
      TextPtr := FLib.result_error_text(ResultHandle, @Len);
      Result.FErrorText := ReadUtf8(TextPtr, Len);

      Len := 0;
      BytesPtr := FLib.result_bytecode(ResultHandle, @Len);
      if (BytesPtr <> nil) and (Len > 0) then
      begin
        SetLength(Result.FBytecode, Len);
        Move(BytesPtr^, Result.FBytecode[0], Len);
      end;

      Count := FLib.result_diagnostic_count(ResultHandle);
      SetLength(Result.FDiagnostics, Count);
      for I := 0 to Count - 1 do
      begin
        Result.FDiagnostics[I].Code := ReadUtf8Z(FLib.result_diagnostic_code(ResultHandle, I));
        Result.FDiagnostics[I].Message := ReadUtf8Z(FLib.result_diagnostic_message(ResultHandle, I));
        Result.FDiagnostics[I].Line := FLib.result_diagnostic_line(ResultHandle, I);
        Result.FDiagnostics[I].Column := FLib.result_diagnostic_column(ResultHandle, I);
      end;

      Result.FReturnValue := Default(TMaxLingoValue);
      Result.FReturnValue.Kind := ToValueKind(FLib.result_return_kind(ResultHandle));
      Result.FReturnValue.BoolValue := FLib.result_return_bool(ResultHandle) <> 0;
      Result.FReturnValue.Int64Value := FLib.result_return_int64(ResultHandle);
      Result.FReturnValue.DoubleValue := FLib.result_return_double(ResultHandle);
      Len := 0;
      TextPtr := FLib.result_return_string(ResultHandle, @Len);
      Result.FReturnValue.StringValue := ReadUtf8(TextPtr, Len);
      Len := 0;
      TextPtr := FLib.result_return_json(ResultHandle, @Len);
      Result.FReturnValue.JsonValue := ReadUtf8(TextPtr, Len);
    finally
      FLib.result_destroy(ResultHandle);
    end;
  except
    Result.Free;
    raise;
  end;
end;

function TMaxLingoEngine.RunSourceOp(const Op: TMaxLingoSourceOpFn; const Source, FileName: string): TMaxLingoResult;
var
  SourceUtf8, FileUtf8: UTF8String;
  HandleOut: PMaxLingoResultHandle;
begin
  SourceUtf8 := UTF8String(Source);
  FileUtf8 := UTF8String(FileName);
  HandleOut := Op(FHandle, PAnsiChar(SourceUtf8), Length(SourceUtf8), PAnsiChar(FileUtf8));
  Result := MaterializeResult(HandleOut);
end;

function TMaxLingoEngine.Check(const Source, FileName: string): TMaxLingoResult;
begin
  Result := RunSourceOp(FLib.check, Source, FileName);
end;

function TMaxLingoEngine.Compile(const Source, FileName: string): TMaxLingoResult;
begin
  Result := RunSourceOp(FLib.compile, Source, FileName);
end;

function TMaxLingoEngine.Run(const Source, FileName: string): TMaxLingoResult;
begin
  Result := RunSourceOp(FLib.run, Source, FileName);
end;

function TMaxLingoEngine.RunBytecode(const Bytecode: TBytes): TMaxLingoResult;
var
  Ptr: PByte;
  HandleOut: PMaxLingoResultHandle;
begin
  if Length(Bytecode) > 0 then
    Ptr := @Bytecode[0]
  else
    Ptr := nil;
  HandleOut := FLib.run_bytecode(FHandle, Ptr, Length(Bytecode));
  Result := MaterializeResult(HandleOut);
end;

function TMaxLingoEngine.Call(const Func: TMaxLingoFunction; const Args: array of TMaxLingoValue;
  const Name: string): TMaxLingoResult;
var
  FnHandle: PMaxLingoFunctionHandle;
  ArgsHandle: PMaxLingoArgsHandle;
  NameUtf8, U: UTF8String;
  NamePtr: PAnsiChar;
  I: Integer;
  OkPush: Boolean;
  HandleOut: PMaxLingoResultHandle;
begin
  if Func <> nil then
    FnHandle := Func.Handle
  else
    FnHandle := nil;

  ArgsHandle := nil;
  try
    if Length(Args) > 0 then
    begin
      ArgsHandle := FLib.args_create();
      if ArgsHandle = nil then
        raise EMaxLingoError.Create('maxlingo_args_create failed.');
      for I := Low(Args) to High(Args) do
      begin
        OkPush := True;
        if Args[I].IsJsonPayload then
        begin
          U := UTF8String(Args[I].JsonValue);
          OkPush := FLib.args_push_json(ArgsHandle, PAnsiChar(U), Length(U)) <> 0;
        end
        else
        begin
          case Args[I].Kind of
            mlkNull:
              FLib.args_push_null(ArgsHandle);
            mlkBool:
              FLib.args_push_bool(ArgsHandle, Ord(Args[I].BoolValue));
            mlkInt64:
              FLib.args_push_int64(ArgsHandle, Args[I].Int64Value);
            mlkDouble:
              FLib.args_push_double(ArgsHandle, Args[I].DoubleValue);
            mlkString:
              begin
                U := UTF8String(Args[I].StringValue);
                OkPush := FLib.args_push_string(ArgsHandle, PAnsiChar(U), Length(U)) <> 0;
              end;
            mlkFunction:
              begin
                if (Args[I].FunctionValue = nil) or (Args[I].FunctionValue.Handle = nil) then
                  OkPush := False
                else
                  OkPush := FLib.args_push_function(ArgsHandle, Args[I].FunctionValue.Handle) <> 0;
              end;
          else
            begin
              U := UTF8String(Args[I].StringValue);
              OkPush := FLib.args_push_string(ArgsHandle, PAnsiChar(U), Length(U)) <> 0;
            end;
          end;
        end;
        if not OkPush then
        begin
          Result := TMaxLingoResult.Create;
          Result.FOk := False;
          Result.FStatus := mlsInvalidArgument;
          Result.FErrorText := Format('Invalid argument at index %d.', [I]);
          Result.FReturnValue := TMaxLingoValue.NullValue;
          Exit;
        end;
      end;
    end;

    if Name <> '' then
    begin
      NameUtf8 := UTF8String(Name);
      NamePtr := PAnsiChar(NameUtf8);
    end
    else
      NamePtr := nil;

    HandleOut := FLib.engine_call(FHandle, FnHandle, NamePtr, ArgsHandle);
    Result := MaterializeResult(HandleOut);
  finally
    if ArgsHandle <> nil then
      FLib.args_destroy(ArgsHandle);
  end;
end;

function TMaxLingoEngine.Call(const Func: TMaxLingoFunction; const Name: string): TMaxLingoResult;
begin
  Result := Call(Func, [], Name);
end;

procedure TMaxLingoEngine.ReleaseFunction(const Func: TMaxLingoFunction);
begin
  if Func <> nil then
    Func.Release;
end;

{ TMaxLingoLibrary }

constructor TMaxLingoLibrary.Create(const ADllPath: string);
var
  Candidate: string;
begin
  inherited Create;
  if ADllPath <> '' then
    FDllPath := ADllPath
  else
  begin
    Candidate := IncludeTrailingPathDelimiter(ExtractFilePath(ParamStr(0))) + MAXLINGO_DEFAULT_DLL;
    if FileExists(Candidate) then
      FDllPath := Candidate
    else
      FDllPath := MAXLINGO_DEFAULT_DLL;
  end;

  FDllHandle := LoadLibrary(PChar(FDllPath));
  if FDllHandle = 0 then
    raise EMaxLingoLoadError.CreateFmt('Could not load "%s" (Win32 error %d: %s).',
      [FDllPath, GetLastError, SysErrorMessage(GetLastError)]);

  try
    @abi_version := LoadSymbol('maxlingo_abi_version');
    @version := LoadSymbol('maxlingo_version');
    @engine_create := LoadSymbol('maxlingo_engine_create');
    @engine_destroy := LoadSymbol('maxlingo_engine_destroy');
    @engine_set_max_instructions := LoadSymbol('maxlingo_engine_set_max_instructions');
    @engine_set_max_call_depth := LoadSymbol('maxlingo_engine_set_max_call_depth');
    @engine_set_max_heap_units := LoadSymbol('maxlingo_engine_set_max_heap_units');
    @engine_set_timeout_ms := LoadSymbol('maxlingo_engine_set_timeout_ms');
    @engine_cancel := LoadSymbol('maxlingo_engine_cancel');
    @engine_set_output_callback := LoadSymbol('maxlingo_engine_set_output_callback');
    @engine_set_param := LoadSymbol('maxlingo_engine_set_param');
    @engine_clear_params := LoadSymbol('maxlingo_engine_clear_params');
    @engine_register_module := LoadSymbol('maxlingo_engine_register_module');
    @engine_register_function := LoadSymbol('maxlingo_engine_register_function');
    @check := LoadSymbol('maxlingo_check');
    @compile := LoadSymbol('maxlingo_compile');
    @run := LoadSymbol('maxlingo_run');
    @run_bytecode := LoadSymbol('maxlingo_run_bytecode');
    @function_release := LoadSymbol('maxlingo_function_release');
    @function_is_released := LoadSymbol('maxlingo_function_is_released');
    @function_equals := LoadSymbol('maxlingo_function_equals');
    @args_create := LoadSymbol('maxlingo_args_create');
    @args_destroy := LoadSymbol('maxlingo_args_destroy');
    @args_clear := LoadSymbol('maxlingo_args_clear');
    @args_push_null := LoadSymbol('maxlingo_args_push_null');
    @args_push_bool := LoadSymbol('maxlingo_args_push_bool');
    @args_push_int64 := LoadSymbol('maxlingo_args_push_int64');
    @args_push_double := LoadSymbol('maxlingo_args_push_double');
    @args_push_string := LoadSymbol('maxlingo_args_push_string');
    @args_push_json := LoadSymbol('maxlingo_args_push_json');
    @args_push_function := LoadSymbol('maxlingo_args_push_function');
    @engine_call := LoadSymbol('maxlingo_engine_call');
    @result_destroy := LoadSymbol('maxlingo_result_destroy');
    @result_ok := LoadSymbol('maxlingo_result_ok');
    @result_status := LoadSymbol('maxlingo_result_status');
    @result_output := LoadSymbol('maxlingo_result_output');
    @result_error_text := LoadSymbol('maxlingo_result_error_text');
    @result_bytecode := LoadSymbol('maxlingo_result_bytecode');
    @result_diagnostic_count := LoadSymbol('maxlingo_result_diagnostic_count');
    @result_diagnostic_code := LoadSymbol('maxlingo_result_diagnostic_code');
    @result_diagnostic_message := LoadSymbol('maxlingo_result_diagnostic_message');
    @result_diagnostic_line := LoadSymbol('maxlingo_result_diagnostic_line');
    @result_diagnostic_column := LoadSymbol('maxlingo_result_diagnostic_column');
    @result_return_kind := LoadSymbol('maxlingo_result_return_kind');
    @result_return_bool := LoadSymbol('maxlingo_result_return_bool');
    @result_return_int64 := LoadSymbol('maxlingo_result_return_int64');
    @result_return_double := LoadSymbol('maxlingo_result_return_double');
    @result_return_string := LoadSymbol('maxlingo_result_return_string');
    @result_return_json := LoadSymbol('maxlingo_result_return_json');
    @call_arg_count := LoadSymbol('maxlingo_call_arg_count');
    @call_arg_kind := LoadSymbol('maxlingo_call_arg_kind');
    @call_arg_bool := LoadSymbol('maxlingo_call_arg_bool');
    @call_arg_int64 := LoadSymbol('maxlingo_call_arg_int64');
    @call_arg_double := LoadSymbol('maxlingo_call_arg_double');
    @call_arg_string := LoadSymbol('maxlingo_call_arg_string');
    @call_arg_json := LoadSymbol('maxlingo_call_arg_json');
    @call_arg_function := LoadSymbol('maxlingo_call_arg_function');
    @call_return_null := LoadSymbol('maxlingo_call_return_null');
    @call_return_bool := LoadSymbol('maxlingo_call_return_bool');
    @call_return_int64 := LoadSymbol('maxlingo_call_return_int64');
    @call_return_double := LoadSymbol('maxlingo_call_return_double');
    @call_return_string := LoadSymbol('maxlingo_call_return_string');
    @call_return_json := LoadSymbol('maxlingo_call_return_json');
    @call_return_function := LoadSymbol('maxlingo_call_return_function');
    @call_set_error := LoadSymbol('maxlingo_call_set_error');

    FAbiVersion := abi_version();
    if FAbiVersion <> MAXLINGO_ABI_VERSION then
      raise EMaxLingoLoadError.CreateFmt('Unsupported MaxLingo ABI version %d (expected %d) in "%s".',
        [FAbiVersion, MAXLINGO_ABI_VERSION, FDllPath]);
    FVersion := ReadUtf8Z(version());
  except
    FreeLibrary(FDllHandle);
    FDllHandle := 0;
    raise;
  end;
end;

destructor TMaxLingoLibrary.Destroy;
begin
  if FDllHandle <> 0 then
  begin
    FreeLibrary(FDllHandle);
    FDllHandle := 0;
  end;
  inherited;
end;

function TMaxLingoLibrary.LoadSymbol(const Name: AnsiString): Pointer;
begin
  Result := GetProcAddress(FDllHandle, PAnsiChar(Name));
  if Result = nil then
    raise EMaxLingoLoadError.CreateFmt('Export "%s" not found in "%s".', [string(Name), FDllPath]);
end;

function TMaxLingoLibrary.CreateEngine: TMaxLingoEngine;
begin
  Result := TMaxLingoEngine.Create(Self);
end;

end.
