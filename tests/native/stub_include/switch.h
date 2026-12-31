/* Minimal host stub for <switch.h>, only the declarations used by the host
 * tests of src/native/switch_saves.c and src/native/shared/heap.c. */
#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

typedef uint32_t Result;
typedef uint64_t u64;
typedef int64_t s64;
typedef uint32_t u32;
typedef uint8_t u8;
typedef uint16_t u16;
typedef int32_t s32;

#define R_SUCCEEDED(r) ((r) == 0)
#define R_FAILED(r) ((r) != 0)

/* ---- switch_saves.c (save data info / fsdev) ---- */
typedef struct { int handle; int closes; } FsFileSystem;
typedef struct { int dummy; } FsSaveDataInfoReader;

typedef struct { u64 uid[2]; } FsSaveDataInfo_uid;
typedef struct {
    u64 application_id;
    FsSaveDataInfo_uid uid;
    u64 save_data_id;
    u64 size;
    u8 save_data_space_id;
    u8 save_data_type;
    u8 save_data_rank;
    u8 save_data_index;
} FsSaveDataInfo;

typedef struct {
    u64 application_id;
    FsSaveDataInfo_uid uid;
    u8 save_data_type;
    u8 save_data_rank;
    u16 save_data_index;
    u64 system_save_data_id;
} FsSaveDataAttribute;

typedef enum {
    FsSaveDataSpaceId_All = -1,
    FsSaveDataSpaceId_System = 0,
    FsSaveDataSpaceId_User = 1,
    FsSaveDataSpaceId_SdUser = 2
} FsSaveDataSpaceId;

enum { FsSaveDataType_Account = 1 };
enum { FsSaveDataRank_Primary = 0, FsSaveDataRank_Backup = 1 };

Result fsOpenSaveDataInfoReader(FsSaveDataInfoReader *reader, FsSaveDataSpaceId space);
Result fsSaveDataInfoReaderRead(FsSaveDataInfoReader *reader, FsSaveDataInfo *infos, s64 count, s64 *out_count);
void fsSaveDataInfoReaderClose(FsSaveDataInfoReader *reader);
Result fsOpenReadOnlySaveDataFileSystem(FsFileSystem *out, FsSaveDataSpaceId space, const FsSaveDataAttribute *attr);
int fsdevMountDevice(const char *name, FsFileSystem fs);
int fsdevUnmountDevice(const char *name);
void fsFsClose(FsFileSystem *fs);

/* ---- shared/heap.c (libnx heap init) ---- */
#define InfoType_TotalMemorySize 0
#define InfoType_UsedMemorySize 1
#define CUR_PROCESS_HANDLE ((u32)0xFFFF8001u)
typedef u64 Handle;

bool envHasHeapOverride(void);
void *envGetHeapOverrideAddr(void);
size_t envGetHeapOverrideSize(void);
Result svcGetInfo(u64 *out, u32 id, Handle handle, u64 id0);
Result svcSetHeapSize(void **out, size_t size);
void diagAbortWithResult(Result rc);

#define Module_Libnx 0
#define LibnxError_HeapAllocFailed 0
#define MAKERESULT(module, error) ((((u32)(module)) << 9) | (u32)(error))

/* ---- shared/io_util.c host test ---- */
typedef struct { int id; } Mutex;
typedef struct { int id; } Thread;
void mutexInit(Mutex *m);
void mutexLock(Mutex *m);
void mutexUnlock(Mutex *m);
Result threadCreate(Thread *t, void (*entry)(void *), void *arg, void *stack, size_t stack_size, int prio, int cpuid);
Result threadStart(Thread *t);
void threadWaitForExit(Thread *t);
void threadClose(Thread *t);
void svcSleepThread(u64 ns);
void svcOutputDebugString(const char *str, size_t size);
