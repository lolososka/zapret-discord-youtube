#define WIN32_LEAN_AND_MEAN
#include <winsock2.h>
#include <windows.h>
#include <stdio.h>
#include "windivert.h"

static HANDLE (*wd_open)(const char *,WINDIVERT_LAYER,INT16,UINT64);
static BOOL (*wd_recv)(HANDLE,PVOID,UINT,UINT *,WINDIVERT_ADDRESS *);
static BOOL (*wd_send)(HANDLE,const VOID *,UINT,UINT *,const WINDIVERT_ADDRESS *);
static BOOL (*wd_close)(HANDLE);
static BOOL (*wd_shutdown)(HANDLE,WINDIVERT_SHUTDOWN);
static HANDLE top, middle, passthrough;
static volatile LONG middle_count,top_count;
static DWORD WINAPI pump_middle(void *unused)
{
    (void)unused;
    unsigned char packet[65535]; UINT length; WINDIVERT_ADDRESS address;
    while(wd_recv(middle,packet,sizeof(packet),&length,&address)) {
        InterlockedIncrement(&middle_count);
        if(!wd_send(middle,packet,length,NULL,&address)) break;
    }
    return 0;
}
static DWORD WINAPI pump_top(void *unused)
{
    (void)unused;
    unsigned char packet[65535]; UINT length; WINDIVERT_ADDRESS address;
    while(wd_recv(top,packet,sizeof(packet),&length,&address)) {
        InterlockedIncrement(&top_count);
        HANDLE destination = length && packet[length-1]=='B' ? passthrough : top;
        if(!wd_send(destination,packet,length,NULL,&address)) break;
    }
    return 0;
}
int wmain(int argc,wchar_t **argv)
{
    if(argc!=3) return 2;
    int error=0,ok_a=0,ok_b=0;
    HMODULE module=LoadLibraryExW(argv[1],NULL,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
    if(!module) return 3;
    wd_open=(void *)GetProcAddress(module,"WinDivertOpen");
    wd_recv=(void *)GetProcAddress(module,"WinDivertRecv");
    wd_send=(void *)GetProcAddress(module,"WinDivertSend");
    wd_close=(void *)GetProcAddress(module,"WinDivertClose");
    wd_shutdown=(void *)GetProcAddress(module,"WinDivertShutdown");
    if(!wd_open||!wd_recv||!wd_send||!wd_close||!wd_shutdown) return 4;
    WSADATA data; WSAStartup(MAKEWORD(2,2),&data);
    SOCKET server=socket(AF_INET,SOCK_DGRAM,IPPROTO_UDP), client=socket(AF_INET,SOCK_DGRAM,IPPROTO_UDP);
    struct sockaddr_in endpoint={0}; endpoint.sin_family=AF_INET; endpoint.sin_addr.s_addr=htonl(INADDR_LOOPBACK);
    int endpoint_size=sizeof(endpoint);
    if(bind(server,(struct sockaddr *)&endpoint,sizeof(endpoint))||getsockname(server,(struct sockaddr *)&endpoint,&endpoint_size)) return 5;
    DWORD timeout=3000; setsockopt(server,SOL_SOCKET,SO_RCVTIMEO,(char *)&timeout,sizeof(timeout));
    char filter[256]; snprintf(filter,sizeof(filter),"loopback and outbound and ip and udp and ip.DstAddr == 127.0.0.1 and udp.DstPort == %u",ntohs(endpoint.sin_port));
    top=wd_open(filter,WINDIVERT_LAYER_NETWORK,100,0);
    middle=wd_open(filter,WINDIVERT_LAYER_NETWORK,0,0);
    passthrough=wd_open("false",WINDIVERT_LAYER_NETWORK,-100,WINDIVERT_FLAG_SEND_ONLY);
    if(top==INVALID_HANDLE_VALUE||middle==INVALID_HANDLE_VALUE||passthrough==INVALID_HANDLE_VALUE) {error=GetLastError();goto cleanup;}
    HANDLE t1=CreateThread(NULL,0,pump_middle,NULL,0,NULL),t2=CreateThread(NULL,0,pump_top,NULL,0,NULL);
    char buffer[8];
    sendto(client,"A",1,0,(struct sockaddr *)&endpoint,sizeof(endpoint));
    ok_a=recv(server,buffer,sizeof(buffer),0)==1 && buffer[0]=='A' && middle_count==1;
    sendto(client,"B",1,0,(struct sockaddr *)&endpoint,sizeof(endpoint));
    ok_b=recv(server,buffer,sizeof(buffer),0)==1 && buffer[0]=='B' && middle_count==1;
    wd_shutdown(top,WINDIVERT_SHUTDOWN_RECV); wd_shutdown(middle,WINDIVERT_SHUTDOWN_RECV);
    WaitForSingleObject(t1,2000); WaitForSingleObject(t2,2000); CloseHandle(t1);CloseHandle(t2);
cleanup:
    if(top!=INVALID_HANDLE_VALUE)wd_close(top);
    if(middle!=INVALID_HANDLE_VALUE)wd_close(middle);
    if(passthrough!=INVALID_HANDLE_VALUE)wd_close(passthrough);
    closesocket(server);closesocket(client);WSACleanup();FreeLibrary(module);
    FILE *report=_wfopen(argv[2],L"wb");
    if(report){fprintf(report,"{\"selectedReachedEngine\":%s,\"otherSkippedEngine\":%s,\"topPackets\":%ld,\"enginePackets\":%ld,\"error\":%d}",ok_a?"true":"false",ok_b?"true":"false",top_count,middle_count,error);fclose(report);}
    return ok_a&&ok_b?0:1;
}
