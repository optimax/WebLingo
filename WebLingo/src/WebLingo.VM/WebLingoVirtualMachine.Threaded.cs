#if NATIVE_CSHARP
using System.Runtime.CompilerServices;
using WebLingo.Bytecode;
using WebLingo.Core;
using WebLingo.Runtime;

namespace WebLingo.VM;

public sealed partial class WebLingoVirtualMachine
{
    [AttributeUsage(AttributeTargets.Method)]
    private sealed class NativeTailHandlerAttribute : Attribute { }

    private const int OpTableSize = (int)OpRemConstEqZeroJumpIfFalse + 1;

    private sealed partial class Execution
    {
        private unsafe WebLingoInstruction* _tAllCodePtr;
        private unsafe WebLingoValue* _tStackPtr;
        private unsafe MemberSite* _tSitesPtr;
        private unsafe CallFrame* _tCallPtr;
        private unsafe FastDiv* _tFastDivsPtr;
        private unsafe WebLingoMember* _tNameMembersPtr;
        private unsafe int* _tNameIdsPtr;
        private int _tPc;
        private int _tRemaining;
        private int _tCodeBase;
        private int _tCodeLength;
        private int _tRegBase;
        private WebLingoValue _tClosure;
        private bool _tExactBudget;
        private int _tMinRem;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static unsafe int EnterThreaded(
            Execution self, WebLingoInstruction* codePtr, WebLingoValue* regPtr, WebLingoValue* constPtr,
            int pc, int remaining, void** table) =>
            ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                table[(int)codePtr[pc].OpCode])(self, codePtr, regPtr, constPtr, pc, remaining, table);

        private static unsafe void InitThreadedTable(void** table)
        {
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pFallback = &Op_Fallback;
            for (var i = 0; i < OpTableSize; i++) table[i] = pFallback;

            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pLoadConstant = &Op_LoadConstant;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pMove = &Op_Move;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pLoadNull = &Op_LoadNull;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pLoadBoolean = &Op_LoadBoolean;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pAdd = &Op_Add;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pSubtract = &Op_Subtract;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pMultiply = &Op_Multiply;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pRemainder = &Op_Remainder;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pAddConstant = &Op_AddConstant;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pSubtractConstant = &Op_SubtractConstant;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pMultiplyConstant = &Op_MultiplyConstant;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pRemainderConstant = &Op_RemainderConstant;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pEqual = &Op_Equal;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pNotEqual = &Op_NotEqual;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pLess = &Op_Less;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pLessOrEqual = &Op_LessOrEqual;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pGreater = &Op_Greater;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pGreaterOrEqual = &Op_GreaterOrEqual;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pEqualConstant = &Op_EqualConstant;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pNotEqualConstant = &Op_NotEqualConstant;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pLessConstant = &Op_LessConstant;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pLessOrEqualConstant = &Op_LessOrEqualConstant;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pGreaterConstant = &Op_GreaterConstant;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pGreaterOrEqualConstant = &Op_GreaterOrEqualConstant;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pJump = &Op_Jump;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pJumpIfFalse = &Op_JumpIfFalse;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pJumpIfTrue = &Op_JumpIfTrue;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pLoadCapture = &Op_LoadCapture;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pStoreCapture = &Op_StoreCapture;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pLoadCell = &Op_LoadCell;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pStoreCell = &Op_StoreCell;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pGetIndex = &Op_GetIndex;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pSetIndex = &Op_SetIndex;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pGetMember = &Op_GetMember;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pSetMember = &Op_SetMember;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pGetField = &Op_GetField;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pSetField = &Op_SetField;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pCall = &Op_Call;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pCallMethod = &Op_CallMethod;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pNew = &Op_New;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pReturn = &Op_Return;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pReturnValue = &Op_ReturnValue;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pForStepLessConst = &Op_ForStepLessConst;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pForStepLessArrayLen = &Op_ForStepLessArrayLen;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pRemConstEqZeroJumpIfFalse = &Op_RemConstEqZeroJumpIfFalse;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pEqualConstJumpIfFalse = &Op_EqualConstJumpIfFalse;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pLessConstJumpIfFalse = &Op_LessConstJumpIfFalse;
            delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int> pLessConstJumpIfTrue = &Op_LessConstJumpIfTrue;

            table[(int)WebLingoOpCode.LoadConstant] = pLoadConstant;
            table[(int)WebLingoOpCode.Move] = pMove;
            table[(int)WebLingoOpCode.LoadNull] = pLoadNull;
            table[(int)WebLingoOpCode.LoadBoolean] = pLoadBoolean;
            table[(int)WebLingoOpCode.Add] = pAdd;
            table[(int)WebLingoOpCode.Subtract] = pSubtract;
            table[(int)WebLingoOpCode.Multiply] = pMultiply;
            table[(int)WebLingoOpCode.Remainder] = pRemainder;
            table[(int)WebLingoOpCode.AddConstant] = pAddConstant;
            table[(int)WebLingoOpCode.SubtractConstant] = pSubtractConstant;
            table[(int)WebLingoOpCode.MultiplyConstant] = pMultiplyConstant;
            table[(int)WebLingoOpCode.RemainderConstant] = pRemainderConstant;
            table[(int)WebLingoOpCode.Equal] = pEqual;
            table[(int)WebLingoOpCode.NotEqual] = pNotEqual;
            table[(int)WebLingoOpCode.Less] = pLess;
            table[(int)WebLingoOpCode.LessOrEqual] = pLessOrEqual;
            table[(int)WebLingoOpCode.Greater] = pGreater;
            table[(int)WebLingoOpCode.GreaterOrEqual] = pGreaterOrEqual;
            table[(int)WebLingoOpCode.EqualConstant] = pEqualConstant;
            table[(int)WebLingoOpCode.NotEqualConstant] = pNotEqualConstant;
            table[(int)WebLingoOpCode.LessConstant] = pLessConstant;
            table[(int)WebLingoOpCode.LessOrEqualConstant] = pLessOrEqualConstant;
            table[(int)WebLingoOpCode.GreaterConstant] = pGreaterConstant;
            table[(int)WebLingoOpCode.GreaterOrEqualConstant] = pGreaterOrEqualConstant;
            table[(int)WebLingoOpCode.Jump] = pJump;
            table[(int)WebLingoOpCode.JumpIfFalse] = pJumpIfFalse;
            table[(int)WebLingoOpCode.JumpIfTrue] = pJumpIfTrue;
            table[(int)WebLingoOpCode.LoadCapture] = pLoadCapture;
            table[(int)WebLingoOpCode.StoreCapture] = pStoreCapture;
            table[(int)WebLingoOpCode.LoadCell] = pLoadCell;
            table[(int)WebLingoOpCode.StoreCell] = pStoreCell;
            table[(int)WebLingoOpCode.GetIndex] = pGetIndex;
            table[(int)WebLingoOpCode.SetIndex] = pSetIndex;
            table[(int)WebLingoOpCode.GetMember] = pGetMember;
            table[(int)WebLingoOpCode.SetMember] = pSetMember;
            table[(int)WebLingoOpCode.GetField] = pGetField;
            table[(int)WebLingoOpCode.SetField] = pSetField;
            table[(int)WebLingoOpCode.Call] = pCall;
            table[(int)WebLingoOpCode.CallMethod] = pCallMethod;
            table[(int)WebLingoOpCode.New] = pNew;
            table[(int)WebLingoOpCode.Return] = pReturn;
            table[(int)WebLingoOpCode.ReturnValue] = pReturnValue;
            table[(int)OpForStepLessConst] = pForStepLessConst;
            table[(int)OpForStepLessArrayLen] = pForStepLessArrayLen;
            table[(int)OpRemConstEqZeroJumpIfFalse] = pRemConstEqZeroJumpIfFalse;
            table[(int)OpEqualConstJumpIfFalse] = pEqualConstJumpIfFalse;
            table[(int)OpLessConstJumpIfFalse] = pLessConstJumpIfFalse;
            table[(int)OpLessConstJumpIfTrue] = pLessConstJumpIfTrue;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool CompareStringsLess(WebLingoValue left, WebLingoValue right) =>
            WebLingoOperators.CompareStrings(heap.GetString(left), heap.GetString(right)) < 0;

        [NativeTailHandler]
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static unsafe int Op_Fallback(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            exec._tPc = pc;
            exec._tRemaining = remaining;
            return 0;
        }

        [NativeTailHandler]
        private static unsafe int Op_LoadConstant(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            regPtr[ins.A] = constPtr[ins.B];
            pc++;
            return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_Move(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            regPtr[ins.A] = regPtr[ins.B];
            pc++;
            return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_LoadNull(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            regPtr[codePtr[pc].A] = WebLingoValue.Null;
            pc++;
            return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_LoadBoolean(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            regPtr[ins.A] = WebLingoValue.FromBoolean(ins.B != 0);
            pc++;
            return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_Add(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = regPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                var a = left.AsInt64;
                var b = right.AsInt64;
                var sum = unchecked(a + b);
                if (((a ^ sum) & (b ^ sum)) >= 0)
                {
                    regPtr[ins.A] = WebLingoValue.FromInt64(sum);
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
            }
            else if (left.Kind == WebLingoValueKind.String && right.Kind == WebLingoValueKind.String)
            {
                if (exec._tHeap.TryAllocateStringConcat(left, right, out var concatRes, out _))
                {
                    regPtr[ins.A] = concatRes;
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_Subtract(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = regPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                var a = left.AsInt64;
                var b = right.AsInt64;
                var diff = unchecked(a - b);
                if (((a ^ b) & (a ^ diff)) >= 0)
                {
                    regPtr[ins.A] = WebLingoValue.FromInt64(diff);
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_Multiply(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = regPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                var high = Math.BigMul(left.AsInt64, right.AsInt64, out var low);
                if (high == low >> 63)
                {
                    regPtr[ins.A] = WebLingoValue.FromInt64(low);
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_Remainder(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = regPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                var b = right.AsInt64;
                if (b is not (0 or -1))
                {
                    regPtr[ins.A] = WebLingoValue.FromInt64(left.AsInt64 % b);
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_AddConstant(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = constPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                var a = left.AsInt64;
                var b = right.AsInt64;
                var sum = unchecked(a + b);
                if (((a ^ sum) & (b ^ sum)) >= 0)
                {
                    regPtr[ins.A] = WebLingoValue.FromInt64(sum);
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
            }
            else if (left.Kind == WebLingoValueKind.String && right.Kind == WebLingoValueKind.String)
            {
                if (exec._tHeap.TryAllocateStringConcat(left, right, out var concatRes, out _))
                {
                    regPtr[ins.A] = concatRes;
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_SubtractConstant(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = constPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                var a = left.AsInt64;
                var b = right.AsInt64;
                var diff = unchecked(a - b);
                if (((a ^ b) & (a ^ diff)) >= 0)
                {
                    regPtr[ins.A] = WebLingoValue.FromInt64(diff);
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_MultiplyConstant(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = constPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                var high = Math.BigMul(left.AsInt64, right.AsInt64, out var low);
                if (high == low >> 63)
                {
                    regPtr[ins.A] = WebLingoValue.FromInt64(low);
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_RemainderConstant(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            if (left.Kind == WebLingoValueKind.Int64)
            {
                var a = left.AsInt64;
                if (a >= 0)
                {
                    var fd = exec._tFastDivsPtr[ins.C];
                    if (fd.Divisor > 0)
                    {
                        long rem;
                        if (fd.Magic == 0)
                        {
                            rem = a & (fd.Divisor - 1);
                        }
                        else
                        {
                            var q = Math.BigMul((ulong)a, fd.Magic, out _) >> fd.Shift;
                            rem = a - (long)q * fd.Divisor;
                        }
                        regPtr[ins.A] = WebLingoValue.FromInt64(rem);
                        pc++;
                        return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                            table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                    }
                }
                var rightInt = constPtr[ins.C];
                if (rightInt.Kind == WebLingoValueKind.Int64)
                {
                    var b = rightInt.AsInt64;
                    if (b is not (0 or -1))
                    {
                        regPtr[ins.A] = WebLingoValue.FromInt64(a % b);
                        pc++;
                        return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                            table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                    }
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_ForStepLessConst(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var idx = regPtr[ins.A];
            if (idx.Kind == WebLingoValueKind.Int64 && remaining > exec._tMinRem + 2)
            {
                var a = idx.AsInt64;
                var step = constPtr[ins.B].AsInt64;
                var next = unchecked(a + step);
                if (((a ^ next) & (step ^ next)) >= 0)
                {
                    regPtr[ins.A] = WebLingoValue.FromInt64(next);
                    var nextPc = next < constPtr[ins.C].AsInt64 ? ins.D : pc + 3;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[nextPc].OpCode])(exec, codePtr, regPtr, constPtr, nextPc, remaining - 3, table);
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_ForStepLessArrayLen(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var idx = regPtr[ins.A];
            var arr = regPtr[ins.B];
            if (idx.Kind == WebLingoValueKind.Int64 && arr.Kind == WebLingoValueKind.Array
                && !arr.HasClass && !exec._tHeap.Extended && remaining > exec._tMinRem + 3)
            {
                var a = idx.AsInt64;
                var step = constPtr[ins.C].AsInt64;
                var next = unchecked(a + step);
                if (((a ^ next) & (step ^ next)) >= 0)
                {
                    regPtr[ins.A] = WebLingoValue.FromInt64(next);
                    var nextPc = next < exec._tHeap.ArrayCountFast(arr) ? ins.D : pc + 4;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[nextPc].OpCode])(exec, codePtr, regPtr, constPtr, nextPc, remaining - 4, table);
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_RemConstEqZeroJumpIfFalse(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            if (left.Kind == WebLingoValueKind.Int64)
            {
                var a = left.AsInt64;
                if (a >= 0)
                {
                    var fd = exec._tFastDivsPtr[ins.C];
                    if (fd.Divisor > 0)
                    {
                        long rem;
                        if (fd.Magic == 0)
                        {
                            rem = a & (fd.Divisor - 1);
                        }
                        else
                        {
                            var q = Math.BigMul((ulong)a, fd.Magic, out _) >> fd.Shift;
                            rem = a - (long)q * fd.Divisor;
                        }
                        var nextPc = rem == 0 ? pc + 3 : ins.D;
                        if (nextPc <= pc && remaining - 3 <= exec._tMinRem)
                            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
                        return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                            table[(int)codePtr[nextPc].OpCode])(exec, codePtr, regPtr, constPtr, nextPc, remaining - 3, table);
                    }
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_EqualConstJumpIfFalse(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            if (left.Kind == WebLingoValueKind.Int64)
            {
                var nextPc = left.AsInt64 == constPtr[ins.C].AsInt64 ? pc + 2 : ins.D;
                if (nextPc <= pc && remaining - 2 <= exec._tMinRem)
                    return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[nextPc].OpCode])(exec, codePtr, regPtr, constPtr, nextPc, remaining - 2, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_LessConstJumpIfFalse(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            if (left.Kind == WebLingoValueKind.Int64)
            {
                var nextPc = left.AsInt64 < constPtr[ins.C].AsInt64 ? pc + 2 : ins.D;
                if (nextPc <= pc && remaining - 2 <= exec._tMinRem)
                    return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[nextPc].OpCode])(exec, codePtr, regPtr, constPtr, nextPc, remaining - 2, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_LessConstJumpIfTrue(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            if (left.Kind == WebLingoValueKind.Int64)
            {
                var nextPc = left.AsInt64 < constPtr[ins.C].AsInt64 ? ins.D : pc + 2;
                if (nextPc <= pc && remaining - 2 <= exec._tMinRem)
                    return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[nextPc].OpCode])(exec, codePtr, regPtr, constPtr, nextPc, remaining - 2, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_Equal(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = regPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                regPtr[ins.A] = WebLingoValue.FromBoolean(left.AsInt64 == right.AsInt64);
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_NotEqual(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = regPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                regPtr[ins.A] = WebLingoValue.FromBoolean(left.AsInt64 != right.AsInt64);
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_Less(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = regPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                regPtr[ins.A] = WebLingoValue.FromBoolean(left.AsInt64 < right.AsInt64);
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_LessOrEqual(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = regPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                regPtr[ins.A] = WebLingoValue.FromBoolean(left.AsInt64 <= right.AsInt64);
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_Greater(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = regPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                regPtr[ins.A] = WebLingoValue.FromBoolean(left.AsInt64 > right.AsInt64);
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_GreaterOrEqual(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = regPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                regPtr[ins.A] = WebLingoValue.FromBoolean(left.AsInt64 >= right.AsInt64);
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_EqualConstant(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = constPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                regPtr[ins.A] = WebLingoValue.FromBoolean(left.AsInt64 == right.AsInt64);
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_NotEqualConstant(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = constPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                regPtr[ins.A] = WebLingoValue.FromBoolean(left.AsInt64 != right.AsInt64);
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_LessConstant(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = constPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                regPtr[ins.A] = WebLingoValue.FromBoolean(left.AsInt64 < right.AsInt64);
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            if (left.Kind == WebLingoValueKind.String && right.Kind == WebLingoValueKind.String)
            {
                regPtr[ins.A] = WebLingoValue.FromBoolean(exec.CompareStringsLess(left, right));
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_LessOrEqualConstant(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = constPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                regPtr[ins.A] = WebLingoValue.FromBoolean(left.AsInt64 <= right.AsInt64);
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_GreaterConstant(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = constPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                regPtr[ins.A] = WebLingoValue.FromBoolean(left.AsInt64 > right.AsInt64);
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_GreaterOrEqualConstant(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var left = regPtr[ins.B];
            var right = constPtr[ins.C];
            if (left.Kind == WebLingoValueKind.Int64 && right.Kind == WebLingoValueKind.Int64)
            {
                regPtr[ins.A] = WebLingoValue.FromBoolean(left.AsInt64 >= right.AsInt64);
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_Jump(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            var target = codePtr[pc].A;
            if (target <= pc && remaining - 1 <= exec._tMinRem)
                return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
            return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                table[(int)codePtr[target].OpCode])(exec, codePtr, regPtr, constPtr, target, remaining - 1, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_JumpIfFalse(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var cond = regPtr[ins.A];
            if (cond.Kind == WebLingoValueKind.Boolean)
            {
                var nextPc = cond.AsBoolean ? pc + 1 : ins.B;
                if (nextPc <= pc && remaining - 1 <= exec._tMinRem)
                    return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[nextPc].OpCode])(exec, codePtr, regPtr, constPtr, nextPc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_JumpIfTrue(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var cond = regPtr[ins.A];
            if (cond.Kind == WebLingoValueKind.Boolean)
            {
                var nextPc = cond.AsBoolean ? ins.B : pc + 1;
                if (nextPc <= pc && remaining - 1 <= exec._tMinRem)
                    return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[nextPc].OpCode])(exec, codePtr, regPtr, constPtr, nextPc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_LoadCapture(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            if (exec._tHeap.TryReadClosureCellFast(exec._tClosure, ins.B, out var capVal))
            {
                regPtr[ins.A] = capVal;
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_StoreCapture(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            exec._tHeap.WriteClosureCellFast(exec._tClosure, ins.A, regPtr[ins.B]);
            pc++;
            return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_LoadCell(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            if (exec._tHeap.TryReadCell(regPtr[ins.B], out var cellVal))
            {
                regPtr[ins.A] = cellVal;
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_StoreCell(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            exec._tHeap.WriteCell(regPtr[ins.A], regPtr[ins.B]);
            pc++;
            return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_GetIndex(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var target = regPtr[ins.B];
            var key = regPtr[ins.C];
            if (!target.HasClass)
            {
                if (target.Kind == WebLingoValueKind.Array && key.Kind == WebLingoValueKind.Int64
                    && exec._tHeap.TryGetArrayIndex(target, key.AsInt64, out var arrElem))
                {
                    regPtr[ins.A] = arrElem;
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
                if (target.Kind == WebLingoValueKind.Map && key.Kind == WebLingoValueKind.String
                    && exec._tHeap.TryGetMapString(target, key, out var mapVal))
                {
                    regPtr[ins.A] = mapVal;
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_SetIndex(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var target = regPtr[ins.A];
            var key = regPtr[ins.B];
            var val = regPtr[ins.C];
            if (!target.HasClass)
            {
                if (target.Kind == WebLingoValueKind.Array && key.Kind == WebLingoValueKind.Int64
                    && exec._tHeap.TrySetArrayIndex(target, key.AsInt64, val))
                {
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
                if (target.Kind == WebLingoValueKind.Map && key.Kind == WebLingoValueKind.String
                    && exec._tHeap.TrySetMapString(target, key, val, out _))
                {
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_GetField(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var target = regPtr[ins.B];
            if (target.Kind == WebLingoValueKind.Instance && exec._tHeap.TryGetPlaceById(target, ins.D, exec._tNameIdsPtr[ins.C], out var fieldVal))
            {
                regPtr[ins.A] = fieldVal;
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_SetField(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var target = regPtr[ins.A];
            if (target.Kind == WebLingoValueKind.Instance && exec._tHeap.TrySetPlaceById(target, ins.D, exec._tNameIdsPtr[ins.B], regPtr[ins.C]))
            {
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_GetMember(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var target = regPtr[ins.B];
            if (target.Kind == WebLingoValueKind.Instance)
            {
                ref readonly var site = ref exec._tSitesPtr[exec._tCodeBase + pc];
                if (site.Kind == 1 && exec._tHeap.TryGetPlaceOfById(target, site.DefinitionId, site.Slot, out var cachedField))
                {
                    regPtr[ins.A] = cachedField;
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
                return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
            }
            if (exec._tNameMembersPtr[ins.C] == WebLingoMember.Length && !exec._tHeap.Extended && !target.HasClass)
            {
                if (target.Kind == WebLingoValueKind.String)
                {
                    regPtr[ins.A] = WebLingoValue.FromInt64(exec._tHeap.ScalarCountFast(target));
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
                if (target.Kind == WebLingoValueKind.Array)
                {
                    regPtr[ins.A] = WebLingoValue.FromInt64(exec._tHeap.ArrayCountFast(target));
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
                if (target.Kind == WebLingoValueKind.Map)
                {
                    regPtr[ins.A] = WebLingoValue.FromInt64(exec._tHeap.MapCountFast(target));
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_SetMember(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var target = regPtr[ins.A];
            if (target.Kind == WebLingoValueKind.Instance)
            {
                ref readonly var site = ref exec._tSitesPtr[exec._tCodeBase + pc];
                if (site.Kind == 1 && exec._tHeap.TrySetPlaceOfById(target, site.DefinitionId, site.Slot, regPtr[ins.C]))
                {
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_Call(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            if (remaining - 1 <= exec._tMinRem)
                return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
            ref readonly var ins = ref codePtr[pc];
            var callee = regPtr[ins.B];
            if (callee.Kind == WebLingoValueKind.Function)
            {
                var funcIndex = exec._tHeap.GetClosureFunctionFast(callee);
                var callable = exec._callables[funcIndex];
                if (callable.FastCallArity == ins.D)
                {
                    var depth = exec._depth;
                    var nextDepth = depth + 1;
                    var callPtr = exec._tCallPtr;
                    var nextBase = exec._tRegBase + callPtr[depth].RegLength;
                    var nextEnd = nextBase + callable.RegisterCount;
                    if (nextDepth < exec._callStackLen && nextDepth < exec._maxCallDepth && nextEnd <= exec._stackLen)
                    {
                        var nextMinRem = exec._tExactBudget ? callable.CodeLength : 0;
                        if (remaining - 1 <= nextMinRem)
                            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
                        callPtr[depth].Pc = pc + 1;
                        exec._depth = nextDepth;
                        var cf = callPtr + nextDepth;
                        var nextCodeBase = callable.CodeOffset;
                        cf->CodeBase = exec._tCodeBase = nextCodeBase;
                        cf->CodeLength = exec._tCodeLength = callable.CodeLength;
                        cf->RegBase = exec._tRegBase = nextBase;
                        cf->RegLength = callable.RegisterCount;
                        cf->ResultRegister = ins.A;
                        cf->FunctionIndex = funcIndex;
                        cf->Flags = 0;
                        cf->Closure0 = exec._tClosure = callee;
                        cf->Constructed = WebLingoValue.Null;
                        exec._tMinRem = nextMinRem;
                        if (nextEnd > exec._regHighWater) exec._regHighWater = nextEnd;
                        var dstPtr = exec._tStackPtr + nextBase;
                        var srcPtr = regPtr + ins.C;
                        for (var i = 0; i < ins.D; i++) dstPtr[i] = srcPtr[i];
                        if (callable.NeedsZeroLocals)
                        {
                            for (var i = ins.D; i < callable.RegisterCount; i++) dstPtr[i] = default;
                        }
                        var nextCodePtr = exec._tAllCodePtr + nextCodeBase;
                        return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                            table[(int)nextCodePtr[0].OpCode])(exec, nextCodePtr, dstPtr, constPtr, 0, remaining - 1, table);
                    }
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_CallMethod(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            ref readonly var ins = ref codePtr[pc];
            var target = regPtr[ins.C];
            if (target.Kind == WebLingoValueKind.Instance)
            {
                if (remaining - 1 <= exec._tMinRem)
                    return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
                ref readonly var site = ref exec._tSitesPtr[exec._tCodeBase + pc];
                if (site.Kind == 2 && exec._tHeap.TryGetDeclaredMethodById(target, site.DefinitionId, site.Depth, site.Slot, out var callee)
                    && exec._tNameMembersPtr[ins.B] != WebLingoMember.Dispose && callee.Kind == WebLingoValueKind.Function)
                {
                    var funcIndex = exec._tHeap.GetClosureFunctionFast(callee);
                    var callable = exec._callables[funcIndex];
                    if (callable.FastMethodArity == ins.D)
                    {
                        var depth = exec._depth;
                        var nextDepth = depth + 1;
                        var callPtr = exec._tCallPtr;
                        var nextBase = exec._tRegBase + callPtr[depth].RegLength;
                        var nextEnd = nextBase + callable.RegisterCount;
                        if (nextDepth < exec._callStackLen && nextDepth < exec._maxCallDepth && nextEnd <= exec._stackLen)
                        {
                            var nextMinRem = exec._tExactBudget ? callable.CodeLength : 0;
                            if (remaining - 1 <= nextMinRem)
                                return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
                            callPtr[depth].Pc = pc + 1;
                            exec._depth = nextDepth;
                            var cf = callPtr + nextDepth;
                            var nextCodeBase = callable.CodeOffset;
                            cf->CodeBase = exec._tCodeBase = nextCodeBase;
                            cf->CodeLength = exec._tCodeLength = callable.CodeLength;
                            cf->RegBase = exec._tRegBase = nextBase;
                            cf->RegLength = callable.RegisterCount;
                            cf->ResultRegister = ins.A;
                            cf->FunctionIndex = funcIndex;
                            cf->Flags = 0;
                            cf->Closure0 = exec._tClosure = callee;
                            cf->Constructed = WebLingoValue.Null;
                            exec._tMinRem = nextMinRem;
                            if (nextEnd > exec._regHighWater) exec._regHighWater = nextEnd;
                            var dstPtr = exec._tStackPtr + nextBase;
                            dstPtr[0] = target;
                            var srcPtr = regPtr + ins.C + 1;
                            for (var i = 0; i < ins.D; i++) dstPtr[1 + i] = srcPtr[i];
                            if (callable.NeedsZeroLocals)
                            {
                                for (var i = 1 + ins.D; i < callable.RegisterCount; i++) dstPtr[i] = default;
                            }
                            var nextCodePtr = exec._tAllCodePtr + nextCodeBase;
                            return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                                table[(int)nextCodePtr[0].OpCode])(exec, nextCodePtr, dstPtr, constPtr, 0, remaining - 1, table);
                        }
                    }
                }
                return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
            }
            var memberId = exec._tNameMembersPtr[ins.B];
            if (target.Kind == WebLingoValueKind.Int64 && memberId == WebLingoMember.ToString && ins.D == 0 && !exec._tHeap.ToStringGiven)
            {
                if (exec._tHeap.TryAllocateInt64String(target.AsInt64, out var intStr, out _))
                {
                    regPtr[ins.A] = intStr;
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
                return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
            }
            if (target.Kind == WebLingoValueKind.Array && !target.HasClass && memberId == WebLingoMember.Push && ins.D == 1 && !exec._tHeap.Extended)
            {
                if (exec._tHeap.TryPushArray(target, regPtr[ins.C + 1], out _))
                {
                    regPtr[ins.A] = WebLingoValue.Null;
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
                return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
            }
            if (target.Kind == WebLingoValueKind.String && memberId == WebLingoMember.Contains && ins.D == 1 && !exec._tHeap.Extended
                && regPtr[ins.C + 1].Kind == WebLingoValueKind.String)
            {
                regPtr[ins.A] = WebLingoValue.FromBoolean(exec._tHeap.StringContains(target, regPtr[ins.C + 1]));
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            if (target.Kind == WebLingoValueKind.Map && !target.HasClass && memberId == WebLingoMember.Has && ins.D == 1 && !exec._tHeap.Extended
                && regPtr[ins.C + 1].Kind == WebLingoValueKind.String)
            {
                regPtr[ins.A] = WebLingoValue.FromBoolean(exec._tHeap.MapHasString(target, regPtr[ins.C + 1]));
                pc++;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_New(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            if (remaining - 1 <= exec._tMinRem)
                return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
            ref readonly var ins = ref codePtr[pc];
            var classValue = regPtr[ins.B];
            var depth = exec._depth;
            var nextDepth = depth + 1;
            var callPtr = exec._tCallPtr;
            if (classValue.Kind == WebLingoValueKind.Class && nextDepth < exec._callStackLen && nextDepth < exec._maxCallDepth)
            {
                if (!exec._tHeap.TryAllocateClassInstance(classValue, ins.D, out var instance, out var callee, out var isPlainValue, out _))
                    return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
                if (isPlainValue)
                    return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
                if (callee.Kind == WebLingoValueKind.Null && ins.D == 0)
                {
                    regPtr[ins.A] = instance;
                    pc++;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[pc].OpCode])(exec, codePtr, regPtr, constPtr, pc, remaining - 1, table);
                }
                if (callee.Kind == WebLingoValueKind.Function)
                {
                    var funcIndex = exec._tHeap.GetClosureFunctionFast(callee);
                    var callable = exec._callables[funcIndex];
                    var nextBase = exec._tRegBase + callPtr[depth].RegLength;
                    var nextEnd = nextBase + callable.RegisterCount;
                    if (callable.FastMethodArity == ins.D && nextEnd <= exec._stackLen)
                    {
                        var nextMinRem = exec._tExactBudget ? callable.CodeLength : 0;
                        if (remaining - 1 <= nextMinRem)
                            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
                        callPtr[depth].Pc = pc + 1;
                        exec._depth = nextDepth;
                        var cf = callPtr + nextDepth;
                        var nextCodeBase = callable.CodeOffset;
                        cf->CodeBase = exec._tCodeBase = nextCodeBase;
                        cf->CodeLength = exec._tCodeLength = callable.CodeLength;
                        cf->RegBase = exec._tRegBase = nextBase;
                        cf->RegLength = callable.RegisterCount;
                        cf->ResultRegister = ins.A;
                        cf->FunctionIndex = funcIndex;
                        cf->Flags = 1;
                        cf->Closure0 = exec._tClosure = callee;
                        cf->Constructed = instance;
                        exec._tMinRem = nextMinRem;
                        if (nextEnd > exec._regHighWater) exec._regHighWater = nextEnd;
                        var dstPtr = exec._tStackPtr + nextBase;
                        dstPtr[0] = instance;
                        var srcPtr = regPtr + ins.C;
                        for (var i = 0; i < ins.D; i++) dstPtr[1 + i] = srcPtr[i];
                        if (callable.NeedsZeroLocals)
                        {
                            for (var i = 1 + ins.D; i < callable.RegisterCount; i++) dstPtr[i] = default;
                        }
                        var nextCodePtr = exec._tAllCodePtr + nextCodeBase;
                        return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                            table[(int)nextCodePtr[0].OpCode])(exec, nextCodePtr, dstPtr, constPtr, 0, remaining - 1, table);
                    }
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_Return(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            var depth = exec._depth;
            var cf = exec._tCallPtr + depth;
            if (depth > 0 && cf->Flags <= 1)
            {
                var prevCf = cf - 1;
                var nextMinRem = exec._tExactBudget ? prevCf->CodeLength : 0;
                if (remaining - 1 <= nextMinRem)
                    return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
                var result = cf->Flags == 1 ? cf->Constructed : WebLingoValue.Null;
                var returnTo = cf->ResultRegister;
                exec._depth = depth - 1;
                var prevCodeBase = prevCf->CodeBase;
                exec._tCodeBase = prevCodeBase;
                exec._tCodeLength = prevCf->CodeLength;
                var prevRegBase = prevCf->RegBase;
                exec._tRegBase = prevRegBase;
                exec._tClosure = prevCf->Closure0;
                exec._tMinRem = nextMinRem;
                var prevCodePtr = exec._tAllCodePtr + prevCodeBase;
                var prevRegPtr = exec._tStackPtr + prevRegBase;
                var nextPc = prevCf->Pc;
                prevRegPtr[returnTo] = result;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)prevCodePtr[nextPc].OpCode])(exec, prevCodePtr, prevRegPtr, constPtr, nextPc, remaining - 1, table);
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }

        [NativeTailHandler]
        private static unsafe int Op_ReturnValue(Execution exec, WebLingoInstruction* codePtr, WebLingoValue* regPtr,
            WebLingoValue* constPtr, int pc, int remaining, void** table)
        {
            var result = regPtr[codePtr[pc].A];
            var depth = exec._depth;
            var cf = exec._tCallPtr + depth;
            if (depth > 0 && cf->Flags == 0)
            {
                var prevCf = cf - 1;
                var nextMinRem = exec._tExactBudget ? prevCf->CodeLength : 0;
                if (remaining - 1 <= nextMinRem)
                    return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
                var returnTo = cf->ResultRegister;
                exec._depth = depth - 1;
                var prevCodeBase = prevCf->CodeBase;
                exec._tCodeBase = prevCodeBase;
                exec._tCodeLength = prevCf->CodeLength;
                var prevRegBase = prevCf->RegBase;
                exec._tRegBase = prevRegBase;
                exec._tClosure = prevCf->Closure0;
                exec._tMinRem = nextMinRem;
                var prevCodePtr = exec._tAllCodePtr + prevCodeBase;
                var prevRegPtr = exec._tStackPtr + prevRegBase;
                var nextPc = prevCf->Pc;
                prevRegPtr[returnTo] = result;
                return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                    table[(int)prevCodePtr[nextPc].OpCode])(exec, prevCodePtr, prevRegPtr, constPtr, nextPc, remaining - 1, table);
            }
            if (depth > 0 && cf->Flags == 2)
            {
                if (remaining - 1 <= exec._tMinRem)
                    return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
                var frame = exec._frames[depth];
                if (frame.Waiter is CallsWaiting { FastSort: { } fastSort }
                    && fastSort.TryStepFast(result, out var nx, out var ny))
                {
                    regPtr[0] = nx;
                    regPtr[1] = ny;
                    return ((delegate*<Execution, WebLingoInstruction*, WebLingoValue*, WebLingoValue*, int, int, void**, int>)
                        table[(int)codePtr[0].OpCode])(exec, codePtr, regPtr, constPtr, 0, remaining - 1, table);
                }
            }
            return Op_Fallback(exec, codePtr, regPtr, constPtr, pc, remaining, table);
        }
    }
}
#endif
