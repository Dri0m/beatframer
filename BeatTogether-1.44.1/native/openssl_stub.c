/* ARM64 stand-ins for libcrypto-1_1-x64.dll / libssl-1_1-x64.dll. Ignorance calls only these two at
 * ENet init; the DTLS functions are never reached with the non-SSL enet.dll. Returning 1 = success. */
#include <windows.h>
#include <stdint.h>
#ifdef STUB_CRYPTO
__declspec(dllexport) int OPENSSL_init_crypto(uint64_t opts, const void *settings) { (void)opts; (void)settings; return 1; }
#else
__declspec(dllexport) int OPENSSL_init_ssl(uint64_t opts, const void *settings) { (void)opts; (void)settings; return 1; }
#endif
BOOL WINAPI DllMainCRTStartup(HINSTANCE h, DWORD reason, LPVOID r) { (void)h; (void)reason; (void)r; return TRUE; }
