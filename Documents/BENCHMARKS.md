# WebLingo.Native — Comparative Benchmarks

**Measured:** 2026-12-04 02:43 CST (2026-12-04 08:43 UTC)

## Environment and Methodology

All four runtimes were measured on the same machine using the nine comparative programs from `WebLingo.Benchmarks\Comparative` (each language running an equivalent implementation of the same algorithm and printing the same checksum):

- **Hardware:** Intel Core Ultra 9 285K (x64)
- **OS:** Microsoft Windows 11 Enterprise (10.0.26200)
- **WebLingo.Native:** WebLingo 0.26 native `-O2` build (Perf 10: LLVM `preserve_none` + `musttail` threaded dispatch, load-time superinstructions, `FastDiv`, direct `ArrayObject`, pinned `CallFrame*`, inline `InstanceObject` fields), running precompiled `.wlb` bytecode via `weblingo.exe <file.wlb>`
- **Lua:** Lua 5.4.2 (Windows x64)
- **Node.js:** Node.js v24.19.0 running with `--jitless` (interpreter-only V8 Ignition, no JIT compilation)
- **CPython:** CPython 3.14.7 (Windows x64)

Each benchmark was executed with 1 untimed warm-up run followed by 5 timed runs measured with `System.Diagnostics.Stopwatch`, recording the median wall-clock duration. Every workload row below reports **net execution time** (`total - empty`) so process startup overhead is separated from VM execution time; `empty` reports full process wall-clock time.

## Optimization Progression and Comparative Results (2026-12-04 02:43 CST)

| Benchmark | Baseline Native | Perf 5 (`1dd7c85`) | **Perf 10 (`33ade6d`)** | Lua 5.4.2 | Node v24 `--jitless` | CPython 3.14.7 | Notes |
|---|---:|---:|---:|---:|---:|---:|---|
| `empty` (total) | 50.1 ms | 45.5 ms | **43.9 ms** | 4.6 ms | 37.5 ms | 18.1 ms | Process startup and teardown overhead (subtracted from the 8 workloads below) |
| `loops` | 207.0 ms | 151.7 ms | **70.4 ms** | 71.4 ms | 86.6 ms | 607.8 ms | **2.94× vs baseline**; beats both Lua 5.4.2 and Node `--jitless` via superinstructions (`OpForStepLessConst`, `OpRemConstEqZeroJumpIfFalse`), `FastDiv` magic-multiplier remainders, and threaded dispatch |
| `calls` | 381.0 ms | 50.0 ms | **33.2 ms** | 27.1 ms | 35.8 ms | 50.6 ms | **11.48× vs baseline**; beats Node `--jitless` via pinned `CallFrame*` stack, definite-assignment `NeedsZeroLocals`, `OpLessConstJumpIfFalse`, and `preserve_none` + `musttail` dispatch |
| `closures` | 306.0 ms | 47.5 ms | **38.8 ms** | 24.0 ms | 31.9 ms | 106.9 ms | **7.89× vs baseline**; 2.76× faster than CPython via parallel `_closureFunc`/`_closureCell0` tables, pinned `CallFrame*`, and threaded dispatch |
| `strings` | 280.0 ms | 52.7 ms | **57.7 ms** | 63.5 ms | 18.7 ms | 41.3 ms | **4.85× vs baseline**; beats Lua 5.4.2 by 9% via inline string concat, fast ASCII `ScalarCount`, and threaded `StringContains` / `Int64.toString()` |
| `arrays` | 470.0 ms | 103.7 ms | **65.6 ms** | 52.0 ms | 75.6 ms | 345.3 ms | **7.16× vs baseline**; beats Node `--jitless` by 13% via direct `WebLingoValue[]` backing on `ArrayObject`, `OpForStepLessArrayLen`, `FastDiv`, and threaded `GetIndex`/`SetIndex` |
| `maps` | 360.0 ms | 90.5 ms | **94.2 ms** | 75.8 ms | 35.9 ms | 52.8 ms | **3.82× vs baseline**; separate-chaining string hash table in `MapObject` with generation-checked last-hit cache and single-hash inserts |
| `objects` | 1,835.0 ms | 161.7 ms | **93.0 ms** | 143.5 ms | 57.9 ms | 163.3 ms | **19.73× vs baseline**; beats Lua 5.4.2 by 35% via inline `_place0`..`_place3` on `InstanceObject`, flat `MemberSite[]` ICs, pinned `CallFrame*`, and threaded `GetField`/`SetField`/`CallMethod`/`New` |
| `sort` | 729.0 ms | 66.3 ms | **65.5 ms** | 92.3 ms | 75.2 ms | 200.0 ms | **11.13× vs baseline**; beats both Lua 5.4.2 (29%) and Node `--jitless` (13%) via direct `CopyArrayTo` into `WebLingoSort` and in-frame `FastSort` comparator loop in `Op_ReturnValue` |
| **Sum (8 workloads)** | **4,568.0 ms** | **724.2 ms** | **518.4 ms** | **549.6 ms** | **417.5 ms** | **1,568.0 ms** | **8.81× vs baseline**; faster than Lua 5.4.2 overall (518.4 ms vs 549.6 ms) and 3.02× faster than CPython 3.14.7 |

### Annotations

- **Baseline Native:** Initial native `-O2` port of WebLingo 0.26 before the VM and runtime optimization passes (`Perf 1`–`Perf 10`).
- **Perf 5 (`1dd7c85`, 2026-12-03 23:27 CST):** Result after `Perf 1`–`Perf 5` — pinned-pointer `RunLoop` (`codePtr`/`regPtr`/`constPtr`/`sitesPtr`), EH-free zero-RC `RunLoop` extraction (eliminating Win64 SEH `invoke`/`catchpad` stack spills), inline `Int64` arithmetic, flat `MemberSite[]` ICs with integer `NameId`/`DefinitionId`, parallel `_closureFunc`/`_closureCell0` tables, zero-RC `MapObject` string hashing with last-hit cache, in-frame `WebLingoSort.TryStepFast`, and kind-switched GC sweep.
- **Perf 10 (`33ade6d`, 2026-12-04 02:43 CST):** Cumulative result after `Perf 6`–`Perf 10`:
  - **Perf 6 (`2fcdf29`):** Inline `_place0`..`_place3` storage on `InstanceObject` (spilling only `>= 4` fields into `_overflowPlaces`), inline `NameId0`..`NameId3` on `LayoutDescriptor`, merged field set/init fast paths, and native `FirstCollectionAt = 64 * 1024`.
  - **Perf 7 (`461e71e`):** Pinned unmanaged `CallFrame*` struct stack (`_callStack`, starting at 32 slots with lazy `SyncFrames`), 10 cold scalars moved off `RunLoop` locals onto `Execution` fields to eliminate Win64 register spills, cached forward definite-assignment `NeedsZeroLocalsState` on `WebLingoMemberSites`, and GC high-water clearing in `CopyRoots`.
  - **Perf 8 (`60887dd`):** Direct `WebLingoValue[]? Items` + `int Count` backing storage on `ArrayObject` with lazy `MaterializeList()` for `GetArray`, direct `CopyArrayTo` into `WebLingoSort` without `List` materialization, and `[MethodImpl(AggressiveInlining)]` array fast paths with `[MethodImpl(NoInlining)]` `List` fallbacks.
  - **Perf 9 (`c0e4cc2`):** Load-time superinstruction fusion (`OpForStepLessConst`, `OpForStepLessArrayLen`, `OpRemConstEqZeroJumpIfFalse`, `OpEqualConstJumpIfFalse`, `OpLessConstJumpIfFalse`, `OpLessConstJumpIfTrue`) over the VM's private `_allCode` buffer with zero `.wlb` format change and conservative register-deadness proofs, plus precomputed exact 64-bit unsigned `FastDiv` magic multipliers (`Math.BigMul`) replacing hardware `idiv` for positive constant remainders.
  - **Perf 10 (`f46872d1d` in `DevTools`, `33ade6d` in `WebLingo.Native`):** LLVM `preserve_none` (LLVM CC 21) tail handlers and `musttail` direct `delegate*<...>` dispatch in `ncs`, powering 48 `#if NATIVE_CSHARP` `[NativeTailHandler]` opcode handlers in `WebLingoVirtualMachine.Threaded.cs` (7 register arguments, pinned `_tFastDivsPtr`/`_tNameIdsPtr`/`_tNameMembersPtr`, backward-branch/call budget checks, and zero-risk `Op_Fallback` into `RunLoop`).
- **Comparison Notes:** WebLingo.Native runs precompiled `.wlb` bytecode; Lua 5.4.2, Node.js v24.19.0 `--jitless`, and CPython 3.14.7 run their equivalent source files from `WebLingo.Benchmarks\Comparative`. Because all 8 compute rows report net time (`total - empty`), `empty` startup cost is excluded from the 8-workload sum. Remaining gaps versus Node `--jitless` are concentrated in `strings` and `maps` (dominated by `Int64.toString()` + string concatenation allocation overhead).

## Benchmark Descriptions

- **`empty`** — Process startup and teardown baseline. Imports `std:console` and writes `0`, isolating runtime initialization cost so it can be subtracted from the eight compute workloads.
- **`loops`** — Tight nested integer loop and arithmetic dispatch. Runs a `3,000 × 3,000` nested loop (9,000,000 inner iterations) computing `(i + j) % 3 == 0`; on true branches it accumulates `(sum + i * j) % 1000003`, otherwise increments `sum` by 1. Expected output: `513539`.
- **`calls`** — Recursive function call and return overhead. Computes `fib(30)` using naive binary recursion (`fib(n - 1) + fib(n - 2)`), exercising 2,692,537 function calls and returns. Expected output: `832040`.
- **`closures`** — Closure creation, captured cell mutation, and zero-argument closure invocation. Creates 2,000 `counter(start)` closures, each capturing a mutable local `n`, and invokes each closure 1,000 times (2,000,000 closure calls, 4,000,000 capture reads, and 2,000,000 capture writes). Expected output: `3000000000`.
- **`strings`** — Integer-to-string formatting, string concatenation, lexicographic comparison, length queries, and substring search. Loops 300,000 times building `s = "item" + i.toString()`, comparing `s < "item5"`, reading `s.length`, and checking `s.contains("99")`. Expected output: `2472766`.
- **`arrays`** — Dynamic array growth and indexed read/write throughput. Appends 1,000,000 integers (`i % 1000`) via `push`, then performs 3 full passes over the array reading `a[i]`, summing into an accumulator, and writing back `(a[i] * 7 + round) % 1000` (3,000,000 reads + 3,000,000 writes + 3,000,000 `.length` checks). Expected output: `1498500000`.
- **`maps`** — Hash map insertion, overwrite, membership checks, and lookups with dynamically constructed string keys. Inserts/updates 200,000 entries across 50,000 distinct string keys (`"k" + (i % 50000).toString()`), then probes 200,000 keys (`"k0"` through `"k199999"`) with `m.has(k)` followed by `m[k]` on the 50,000 matching keys. Expected output: `8749975000`.
- **`objects`** — Class instantiation, field access, method dispatch, and garbage collection under high short-lived allocation churn. Defines a `Point(x, y)` class with `add(other)` (allocating and returning a new `Point`) and `sum()` methods, then runs 1,000,000 iterations of `p = p.add(step); total += p.sum() % 7;` (1,000,000 `Point` allocations, 3,000,000 method/constructor calls, 6,000,000 field reads, and 2,000,000 field writes). Expected output: `3000000`.
- **`sort`** — Built-in sorting with a user-supplied comparator callback. Generates 200,000 pseudo-random integers via a Park–Miller LCG (`(x * 16807) % 2147483647`), sorts them with `a.sort((p, q) => p - q)`, and checksums every 1,000th element of the sorted result. Expected output: `332303144`.
