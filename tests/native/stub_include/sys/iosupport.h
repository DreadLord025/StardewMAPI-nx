#pragma once
#include <stddef.h>
#include <sys/types.h>
struct _reent;
typedef struct DIR_ITER DIR_ITER;
typedef struct {
    const char *name;
    ssize_t (*write_r)(struct _reent *r, void *fd, const char *ptr, size_t len);
} devoptab_t;
extern devoptab_t *devoptab_list[3];
#define STD_ERR 2
#define STD_OUT 1
