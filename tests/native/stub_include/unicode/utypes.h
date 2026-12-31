#pragma once
#include <stdint.h>
typedef int32_t UErrorCode;
typedef uint8_t UVersionInfo[4];
#define U_ZERO_ERROR 0
#define U_FAILURE(x) ((x) > 0)
#define U_SUCCESS(x) ((x) <= 0)
const char *u_errorName(UErrorCode code);
