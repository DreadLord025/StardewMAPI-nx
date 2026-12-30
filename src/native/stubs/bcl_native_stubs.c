/*
 * bcl_native_stubs.c - link-only stubs for BCL-native symbols missing from
 * the mono-nx SDK rel-3 static libraries.
 *
 * The AOT objects reference 105 native symbols that none of the linked
 * archives (libSystem.Native.a, libSystem.Globalization.Native.a,
 * libSystem.IO.Compression.Native.a, libmonosgen-2.0.a, ICU, libnx, libc)
 * define:
 *
 *   86 CryptoNative_*       (System.Net.Security AOT object; the
 *                            libSystem.Security.Cryptography.Native.OpenSsl.a
 *                            shim is not shipped by the mono-nx SDK)
 *    (+3 more CryptoNative_* for the .NET 10 SDK: GetDefaultSignatureAlgorithms,
 *     SslSetClientSigalgs, SslSetSigalgs; weak, so a v9 link never pulls them)
 *   17 NetSecurityNative_*  (System.Net.Security AOT object; GSS/Kerberos
 *                            shim libSystem.Net.Security.Native.a is not
 *                            shipped by the mono-nx SDK)
 *    2 allowlisted real-library P/Invokes (SkiaSharp AOT object):
 *      eglGetProcAddress, gnu_get_libc_version
 *
 * "uname" is not referenced by any of the link objects and is not stubbed.
 *
 * Every definition is weak and ignores its arguments, returning 0/NULL (or a
 * static version string for gnu_get_libc_version) so the static link resolves
 * while unused stubs are discarded by --gc-sections. These are link-only
 * placeholders, not crypto/GSS/EGL implementations: single-player Stardew
 * Valley does not use TLS/Kerberos or EGL at start-up. The weak attribute
 * keeps a strongly defined symbol from another object from clashing; because
 * a weak definition keeps static-archive members from being extracted for
 * these symbols, build with BCL_NATIVE_STUBS=0 if the SDK or an extra library
 * starts providing the real OpenSSL/GSS/EGL shims.
 *
 * Keep this list in sync with the undefined symbols of the AOT set; if a new
 * BCL module pulls in more of these symbols the link reports them by name.
 */
#include <stddef.h>
#include <stdint.h>

#if defined(__GNUC__) || defined(__clang__)
#define BCL_NATIVE_WEAK __attribute__((weak))
#else
#define BCL_NATIVE_WEAK
#endif

#define BCL_NATIVE_ZERO_STUB(name) \
    BCL_NATIVE_WEAK uintptr_t name(void) { return 0; }

/* CryptoNative_* (OpenSSL shim, System.Net.Security) */
BCL_NATIVE_ZERO_STUB(CryptoNative_BioCtrlPending)
BCL_NATIVE_ZERO_STUB(CryptoNative_BioDestroy)
BCL_NATIVE_ZERO_STUB(CryptoNative_BioRead)
BCL_NATIVE_ZERO_STUB(CryptoNative_BioWrite)
BCL_NATIVE_ZERO_STUB(CryptoNative_CheckX509Hostname)
BCL_NATIVE_ZERO_STUB(CryptoNative_CheckX509IpAddress)
BCL_NATIVE_ZERO_STUB(CryptoNative_CreateMemoryBio)
BCL_NATIVE_ZERO_STUB(CryptoNative_EncodeOcspRequest)
/* .NET 10 System.Net.Security additions (libnx-net10, v10.0.16) */
BCL_NATIVE_ZERO_STUB(CryptoNative_GetDefaultSignatureAlgorithms)
BCL_NATIVE_ZERO_STUB(CryptoNative_ErrClearError)
BCL_NATIVE_ZERO_STUB(CryptoNative_ErrErrorStringN)
BCL_NATIVE_ZERO_STUB(CryptoNative_ErrGetExceptionError)
BCL_NATIVE_ZERO_STUB(CryptoNative_ErrPeekError)
BCL_NATIVE_ZERO_STUB(CryptoNative_ErrPeekLastError)
BCL_NATIVE_ZERO_STUB(CryptoNative_ErrReasonErrorString)
BCL_NATIVE_ZERO_STUB(CryptoNative_GetOcspRequestDerSize)
BCL_NATIVE_ZERO_STUB(CryptoNative_GetX509NameRawBytes)
BCL_NATIVE_ZERO_STUB(CryptoNative_GetX509NameStackField)
BCL_NATIVE_ZERO_STUB(CryptoNative_GetX509NameStackFieldCount)
BCL_NATIVE_ZERO_STUB(CryptoNative_GetX509StackField)
BCL_NATIVE_ZERO_STUB(CryptoNative_GetX509StackFieldCount)
BCL_NATIVE_ZERO_STUB(CryptoNative_IsSslRenegotiatePending)
BCL_NATIVE_ZERO_STUB(CryptoNative_IsSslStateOK)
BCL_NATIVE_ZERO_STUB(CryptoNative_OcspRequestDestroy)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslAddClientCAs)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslAddExtraChainCert)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCreate)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCtxAddExtraChainCert)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCtxCheckPrivateKey)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCtxCreate)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCtxDestroy)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCtxGetData)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCtxRemoveSession)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCtxSetAlpnSelectCb)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCtxSetCaching)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCtxSetCiphers)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCtxSetData)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCtxSetDefaultOcspCallback)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCtxSetEncryptionPolicy)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCtxSetKeylogCallback)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCtxSetProtocolOptions)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCtxSetQuietShutdown)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCtxUseCertificate)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslCtxUsePrivateKey)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslDestroy)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslDoHandshake)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslGet0AlpnSelected)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslGetCertificate)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslGetClientCAList)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslGetCurrentCipherId)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslGetData)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslGetFinished)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslGetPeerCertChain)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslGetPeerCertificate)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslGetPeerFinished)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslGetServerName)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslGetSession)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslGetVersion)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslRead)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSessionFree)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSessionGetData)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSessionGetHostname)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSessionReused)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSessionSetData)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSessionSetHostname)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSetAcceptState)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSetAlpnProtos)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSetBio)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSetClientCertCallback)
/* .NET 10 System.Net.Security additions (libnx-net10, v10.0.16) */
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSetClientSigalgs)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSetConnectState)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSetData)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSetPostHandshakeAuth)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSetSession)
/* .NET 10 System.Net.Security additions (libnx-net10, v10.0.16) */
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSetSigalgs)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSetTlsExtHostName)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslSetVerifyPeer)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslShutdown)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslStapleOcsp)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslUseCertificate)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslUsePrivateKey)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslV2_3Method)
BCL_NATIVE_ZERO_STUB(CryptoNative_SslWrite)
BCL_NATIVE_ZERO_STUB(CryptoNative_Tls13Supported)
BCL_NATIVE_ZERO_STUB(CryptoNative_X509BuildOcspRequest)
BCL_NATIVE_ZERO_STUB(CryptoNative_X509DecodeOcspToExpiration)
BCL_NATIVE_ZERO_STUB(CryptoNative_X509Destroy)
BCL_NATIVE_ZERO_STUB(CryptoNative_X509UpRef)

/*
 * TLS/GSS are not implemented in this build (no OpenSSL/GSS shim is linked).
 * Report initialisation as FAILED instead of "0 = success" so managed callers
 * fail predictably with an exception before using null handles/contexts
 * instead of pretending that TLS/Kerberos is available.
 */
BCL_NATIVE_WEAK uintptr_t CryptoNative_EnsureOpenSslInitialized(void) { return 1; }
BCL_NATIVE_WEAK uintptr_t NetSecurityNative_EnsureGssInitialized(void) { return 1; }

/* NetSecurityNative_* (GSS/Kerberos shim, System.Net.Security) */
BCL_NATIVE_ZERO_STUB(NetSecurityNative_AcceptSecContext)
BCL_NATIVE_ZERO_STUB(NetSecurityNative_DeleteSecContext)
BCL_NATIVE_ZERO_STUB(NetSecurityNative_DisplayMajorStatus)
BCL_NATIVE_ZERO_STUB(NetSecurityNative_DisplayMinorStatus)
BCL_NATIVE_ZERO_STUB(NetSecurityNative_GetMic)
BCL_NATIVE_ZERO_STUB(NetSecurityNative_ImportPrincipalName)
BCL_NATIVE_ZERO_STUB(NetSecurityNative_ImportUserName)
BCL_NATIVE_ZERO_STUB(NetSecurityNative_InitSecContext)
BCL_NATIVE_ZERO_STUB(NetSecurityNative_InitSecContextEx)
BCL_NATIVE_ZERO_STUB(NetSecurityNative_InitiateCredSpNego)
BCL_NATIVE_ZERO_STUB(NetSecurityNative_InitiateCredWithPassword)
BCL_NATIVE_ZERO_STUB(NetSecurityNative_IsNtlmInstalled)
BCL_NATIVE_ZERO_STUB(NetSecurityNative_ReleaseCred)
BCL_NATIVE_ZERO_STUB(NetSecurityNative_ReleaseGssBuffer)
BCL_NATIVE_ZERO_STUB(NetSecurityNative_ReleaseName)
BCL_NATIVE_ZERO_STUB(NetSecurityNative_VerifyMic)

/*
 * Allowlisted real-library P/Invokes not provided by the linked archives
 * (both are imported by SkiaSharp.PlatformConfiguration):
 *   eglGetProcAddress    - libEGL is not linked (Vulkan backend); NULL is the
 *                          documented "no entry point" result.
 *   gnu_get_libc_version - returns a libc version string; return a valid
 *                          static string instead of NULL so callers that
 *                          format or compare it stay safe.
 */
BCL_NATIVE_WEAK void *eglGetProcAddress(const char *name)
{
    (void)name;
    return NULL;
}

BCL_NATIVE_WEAK const char *gnu_get_libc_version(void)
{
    return "2.0";
}
