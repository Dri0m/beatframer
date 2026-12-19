/* ARM64 replacement for the game's DTLS-enabled enet.dll (ENet-CSharp 2.4.7 + Beat Games SSL additions).
 * Only the non-SSL path is supported: BeatTogether servers report use_ssl=false, so the game passes
 * mode == None. An SSL request fails host creation instead of silently running unencrypted. */
/* ENET_DLL left undefined: enet_host_create is in this same DLL, not imported. */
#include "enet.h"
#include <windows.h>

typedef enum { SSL_MODE_NONE = 0, SSL_MODE_SERVER = 1, SSL_MODE_CLIENT = 2 } SslMode;

/* Layout of Ignorance's ENetSslConfiguration (sequential, LPStr pointers). */
typedef struct {
    int mode;
    const char *certificatePath, *certificate, *privateKeyPath, *privateKey;
    int validateCertificate;
    const char *rootCertificatePath, *rootCertificate, *hostName;
} ENetSslConfiguration;

/* In ws2_32's static import library on mingw, not exported by the DLL. */
const struct in6_addr in6addr_any = {{{0}}};

__declspec(dllexport) ENetHost *enet_host_create_ssl(const ENetAddress *address, size_t peerLimit,
    size_t channelLimit, uint32_t incomingBandwidth, uint32_t outgoingBandwidth, int bufferSize,
    const ENetSslConfiguration *ssl)
{
    if (ssl != NULL && ssl->mode != SSL_MODE_NONE)
        return NULL;
    return enet_host_create(address, peerLimit, channelLimit, incomingBandwidth, outgoingBandwidth, bufferSize);
}

BOOL WINAPI DllMainCRTStartup(HINSTANCE h, DWORD reason, LPVOID r) { (void)h; (void)reason; (void)r; return TRUE; }
