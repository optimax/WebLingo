/*
 * MaxLingo / WebLingo Embedding C ABI (v2)
 *
 * Calling convention: cdecl on all platforms.
 * Strings: UTF-8 everywhere. Input byte_len < 0 means NUL-terminated.
 * Ownership: Returned const char* / const uint8_t* pointers are owned by
 * their result or call handle and remain valid until that handle is freed
 * (or until the host callback returns). Never free returned pointers.
 */

#ifndef MAXLINGO_H
#define MAXLINGO_H

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#if defined(_WIN32)
#  define MAXLINGO_CALL __cdecl
#  if defined(MAXLINGO_STATIC)
#    define MAXLINGO_API
#  elif defined(MAXLINGO_EXPORTS)
#    define MAXLINGO_API __declspec(dllexport)
#  else
#    define MAXLINGO_API __declspec(dllimport)
#  endif
#else
#  define MAXLINGO_CALL
#  define MAXLINGO_API __attribute__((visibility("default")))
#endif

#define MAXLINGO_ABI_VERSION 2

typedef struct maxlingo_engine maxlingo_engine;
typedef struct maxlingo_result maxlingo_result;
typedef struct maxlingo_call maxlingo_call;
typedef struct maxlingo_function maxlingo_function;
typedef struct maxlingo_args maxlingo_args;

typedef enum maxlingo_status {
    MAXLINGO_STATUS_OK = 0,
    MAXLINGO_STATUS_COMPILE_ERROR = 1,
    MAXLINGO_STATUS_RUNTIME_ERROR = 2,
    MAXLINGO_STATUS_BUDGET_EXCEEDED = 3,
    MAXLINGO_STATUS_CANCELLED = 4,
    MAXLINGO_STATUS_INVALID_ARGUMENT = 5
} maxlingo_status;

typedef enum maxlingo_value_kind {
    MAXLINGO_KIND_NULL = 0,
    MAXLINGO_KIND_BOOL = 1,
    MAXLINGO_KIND_INT64 = 2,
    MAXLINGO_KIND_DOUBLE = 3,
    MAXLINGO_KIND_STRING = 4,
    MAXLINGO_KIND_ARRAY = 5,
    MAXLINGO_KIND_MAP = 6,
    MAXLINGO_KIND_OTHER = 7,
    MAXLINGO_KIND_FUNCTION = 8
} maxlingo_value_kind;

typedef void (MAXLINGO_CALL *maxlingo_output_fn)(
    const char* text_utf8,
    int32_t byte_len,
    void* user_data);

/* Return 0 on success, non-zero to fail the call (use maxlingo_call_set_error for code/message). */
typedef int32_t (MAXLINGO_CALL *maxlingo_host_fn)(
    maxlingo_call* call,
    void* user_data);

/* Version and ABI */
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_abi_version(void);
MAXLINGO_API const char* MAXLINGO_CALL maxlingo_version(void);

/* Engine lifecycle and configuration */
MAXLINGO_API maxlingo_engine* MAXLINGO_CALL maxlingo_engine_create(void);
MAXLINGO_API void MAXLINGO_CALL maxlingo_engine_destroy(maxlingo_engine* engine);
MAXLINGO_API void MAXLINGO_CALL maxlingo_engine_set_max_instructions(maxlingo_engine* engine, int64_t max_instructions);
MAXLINGO_API void MAXLINGO_CALL maxlingo_engine_set_max_call_depth(maxlingo_engine* engine, int32_t max_depth);
MAXLINGO_API void MAXLINGO_CALL maxlingo_engine_set_max_heap_units(maxlingo_engine* engine, int64_t max_heap_units);
MAXLINGO_API void MAXLINGO_CALL maxlingo_engine_set_timeout_ms(maxlingo_engine* engine, int32_t timeout_ms);
MAXLINGO_API void MAXLINGO_CALL maxlingo_engine_cancel(maxlingo_engine* engine);
MAXLINGO_API void MAXLINGO_CALL maxlingo_engine_set_output_callback(
    maxlingo_engine* engine,
    maxlingo_output_fn callback,
    void* user_data);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_engine_set_param(
    maxlingo_engine* engine,
    const char* name_utf8,
    const char* value_utf8,
    int32_t value_len);
MAXLINGO_API void MAXLINGO_CALL maxlingo_engine_clear_params(maxlingo_engine* engine);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_engine_register_module(
    maxlingo_engine* engine,
    const char* module_name_utf8,
    const char* source_utf8,
    int32_t source_len);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_engine_register_function(
    maxlingo_engine* engine,
    const char* name_utf8,
    int32_t arity,
    maxlingo_host_fn fn,
    void* user_data);

/* Check, compile, and execute */
MAXLINGO_API maxlingo_result* MAXLINGO_CALL maxlingo_check(
    maxlingo_engine* engine,
    const char* source_utf8,
    int32_t source_len,
    const char* file_name_utf8);
MAXLINGO_API maxlingo_result* MAXLINGO_CALL maxlingo_compile(
    maxlingo_engine* engine,
    const char* source_utf8,
    int32_t source_len,
    const char* file_name_utf8);
MAXLINGO_API maxlingo_result* MAXLINGO_CALL maxlingo_run(
    maxlingo_engine* engine,
    const char* source_utf8,
    int32_t source_len,
    const char* file_name_utf8);
MAXLINGO_API maxlingo_result* MAXLINGO_CALL maxlingo_run_bytecode(
    maxlingo_engine* engine,
    const uint8_t* bytes,
    int32_t byte_len);

/* Retained script functions and call argument builder.
 * A maxlingo_function* returned by maxlingo_call_arg_function keeps its script's heap and globals alive
 * until released with maxlingo_function_release or until maxlingo_engine_destroy is called.
 * The host must still call maxlingo_function_release once per retained handle to free the handle itself.
 */
MAXLINGO_API void MAXLINGO_CALL maxlingo_function_release(maxlingo_function* fn);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_function_is_released(maxlingo_function* fn);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_function_equals(maxlingo_function* a, maxlingo_function* b);

MAXLINGO_API maxlingo_args* MAXLINGO_CALL maxlingo_args_create(void);
MAXLINGO_API void MAXLINGO_CALL maxlingo_args_destroy(maxlingo_args* args);
MAXLINGO_API void MAXLINGO_CALL maxlingo_args_clear(maxlingo_args* args);
MAXLINGO_API void MAXLINGO_CALL maxlingo_args_push_null(maxlingo_args* args);
MAXLINGO_API void MAXLINGO_CALL maxlingo_args_push_bool(maxlingo_args* args, int32_t value);
MAXLINGO_API void MAXLINGO_CALL maxlingo_args_push_int64(maxlingo_args* args, int64_t value);
MAXLINGO_API void MAXLINGO_CALL maxlingo_args_push_double(maxlingo_args* args, double value);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_args_push_string(maxlingo_args* args, const char* utf8, int32_t byte_len);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_args_push_json(maxlingo_args* args, const char* json_utf8, int32_t byte_len);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_args_push_function(maxlingo_args* args, maxlingo_function* fn);

/* Invoke a retained function (name_utf8 may be NULL; args may be NULL for zero arguments). */
MAXLINGO_API maxlingo_result* MAXLINGO_CALL maxlingo_engine_call(
    maxlingo_engine* engine,
    maxlingo_function* fn,
    const char* name_utf8,
    maxlingo_args* args);

/* Result inspection */
MAXLINGO_API void MAXLINGO_CALL maxlingo_result_destroy(maxlingo_result* result);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_result_ok(maxlingo_result* result);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_result_status(maxlingo_result* result);
MAXLINGO_API const char* MAXLINGO_CALL maxlingo_result_output(maxlingo_result* result, int32_t* out_len);
MAXLINGO_API const char* MAXLINGO_CALL maxlingo_result_error_text(maxlingo_result* result, int32_t* out_len);
MAXLINGO_API const uint8_t* MAXLINGO_CALL maxlingo_result_bytecode(maxlingo_result* result, int32_t* out_len);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_result_diagnostic_count(maxlingo_result* result);
MAXLINGO_API const char* MAXLINGO_CALL maxlingo_result_diagnostic_code(maxlingo_result* result, int32_t index);
MAXLINGO_API const char* MAXLINGO_CALL maxlingo_result_diagnostic_message(maxlingo_result* result, int32_t index);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_result_diagnostic_line(maxlingo_result* result, int32_t index);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_result_diagnostic_column(maxlingo_result* result, int32_t index);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_result_return_kind(maxlingo_result* result);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_result_return_bool(maxlingo_result* result);
MAXLINGO_API int64_t MAXLINGO_CALL maxlingo_result_return_int64(maxlingo_result* result);
MAXLINGO_API double MAXLINGO_CALL maxlingo_result_return_double(maxlingo_result* result);
MAXLINGO_API const char* MAXLINGO_CALL maxlingo_result_return_string(maxlingo_result* result, int32_t* out_len);
MAXLINGO_API const char* MAXLINGO_CALL maxlingo_result_return_json(maxlingo_result* result, int32_t* out_len);

/* Host callback inspection and return values */
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_call_arg_count(maxlingo_call* call);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_call_arg_kind(maxlingo_call* call, int32_t index);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_call_arg_bool(maxlingo_call* call, int32_t index);
MAXLINGO_API int64_t MAXLINGO_CALL maxlingo_call_arg_int64(maxlingo_call* call, int32_t index);
MAXLINGO_API double MAXLINGO_CALL maxlingo_call_arg_double(maxlingo_call* call, int32_t index);
MAXLINGO_API const char* MAXLINGO_CALL maxlingo_call_arg_string(maxlingo_call* call, int32_t index, int32_t* out_len);
MAXLINGO_API const char* MAXLINGO_CALL maxlingo_call_arg_json(maxlingo_call* call, int32_t index, int32_t* out_len);
MAXLINGO_API maxlingo_function* MAXLINGO_CALL maxlingo_call_arg_function(maxlingo_call* call, int32_t index);
MAXLINGO_API void MAXLINGO_CALL maxlingo_call_return_null(maxlingo_call* call);
MAXLINGO_API void MAXLINGO_CALL maxlingo_call_return_bool(maxlingo_call* call, int32_t value);
MAXLINGO_API void MAXLINGO_CALL maxlingo_call_return_int64(maxlingo_call* call, int64_t value);
MAXLINGO_API void MAXLINGO_CALL maxlingo_call_return_double(maxlingo_call* call, double value);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_call_return_string(maxlingo_call* call, const char* utf8, int32_t byte_len);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_call_return_json(maxlingo_call* call, const char* json_utf8, int32_t byte_len);
MAXLINGO_API int32_t MAXLINGO_CALL maxlingo_call_return_function(maxlingo_call* call, maxlingo_function* fn);
MAXLINGO_API void MAXLINGO_CALL maxlingo_call_set_error(maxlingo_call* call, const char* code_utf8, const char* message_utf8);

#ifdef __cplusplus
}
#endif

#endif /* MAXLINGO_H */
