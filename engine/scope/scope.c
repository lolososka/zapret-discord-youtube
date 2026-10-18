/* SPDX-License-Identifier: MIT
 * Optional process-ownership gate for the user's own winws instance.
 * Unclassified/ambiguous traffic passes unchanged, never to the bypass engine.
 */
#define WIN32_LEAN_AND_MEAN
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <iphlpapi.h>
#include <stdio.h>
#include <stdlib.h>
#include <wchar.h>
#include <stdint.h>
#include "windivert.h"

#define MAX_RULES 64
#define PATH_CAP 4096
#define CMD_CAP 32768
#define FILE_CAP (1024*1024)
typedef struct {wchar_t path[MAX_RULES][PATH_CAP]; unsigned count;} RULES;
typedef struct {void *data; ULONG capacity;} OWNER_TABLE;
static RULES rules;
static OWNER_TABLE tcp4,tcp6,udp4,udp6;
static HANDLE capture=INVALID_HANDLE_VALUE,pass=INVALID_HANDLE_VALUE,reflection=INVALID_HANDLE_VALUE,stop_event,child_job,ready_event;
static DWORD engine_pid;
static volatile LONG fatal_error;
static volatile LONG64 scope_selected,scope_passthrough;
static HANDLE (*wd_open)(const char *,WINDIVERT_LAYER,INT16,UINT64);
static BOOL (*wd_recv)(HANDLE,PVOID,UINT,UINT *,WINDIVERT_ADDRESS *);
static BOOL (*wd_send)(HANDLE,const VOID *,UINT,UINT *,const WINDIVERT_ADDRESS *);
static BOOL (*wd_close)(HANDLE);
static BOOL (*wd_shutdown)(HANDLE,WINDIVERT_SHUTDOWN);
static BOOL (*wd_parse)(const VOID *,UINT,PWINDIVERT_IPHDR *,PWINDIVERT_IPV6HDR *,UINT8 *,PWINDIVERT_ICMPHDR *,PWINDIVERT_ICMPV6HDR *,PWINDIVERT_TCPHDR *,PWINDIVERT_UDPHDR *,PVOID *,UINT *,PVOID *,UINT *);

static int load_rules(const wchar_t *file)
{
    FILE *stream=_wfopen(file,L"rb"); if(!stream)return 0;
    fseek(stream,0,SEEK_END); long size=ftell(stream); rewind(stream);
    if(size<=0||size>262144){fclose(stream);return 0;}
    char *bytes=calloc((size_t)size+1,1);
    if(!bytes){fclose(stream);return 0;}
    size_t got=fread(bytes,1,(size_t)size,stream); fclose(stream);
    if(got!=(size_t)size||memchr(bytes,0,got)){free(bytes);return 0;}
    char *cursor=bytes; rules.count=0;
    while(*cursor){
        char *end=strchr(cursor,'\n'); if(end)*end=0;
        size_t length=strlen(cursor); if(length&&cursor[length-1]=='\r')cursor[--length]=0;
        if(!length||rules.count==MAX_RULES||length>PATH_CAP*3){free(bytes);return 0;}
        int converted=MultiByteToWideChar(CP_UTF8,MB_ERR_INVALID_CHARS,cursor,-1,rules.path[rules.count],PATH_CAP);
        if(converted<=1){free(bytes);return 0;}
        wchar_t *path=rules.path[rules.count];
        if(wcslen(path)<7||path[1]!=L':'||path[2]!=L'\\'||_wcsicmp(path+wcslen(path)-4,L".exe")||wcschr(path,L'\n')||wcschr(path,L'\r')){free(bytes);return 0;}
        rules.count++;
        if(!end)break; cursor=end+1;
    }
    free(bytes); return rules.count>0;
}
static int selected_pid(DWORD pid)
{
    if(!pid)return 0;
    HANDLE process=OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION,FALSE,pid);
    if(!process)return 0;
    wchar_t path[PATH_CAP]; DWORD length=PATH_CAP; int selected=0;
    if(QueryFullProcessImageNameW(process,0,path,&length)){
        for(unsigned i=0;i<rules.count;i++)if(CompareStringOrdinal(path,-1,rules.path[i],-1,TRUE)==CSTR_EQUAL){selected=1;break;}
    }
    CloseHandle(process);return selected;
}
static int load_table(OWNER_TABLE *table,ULONG family,int tcp)
{
    if(!table->data){table->capacity=16384;table->data=malloc(table->capacity);if(!table->data)return 0;}
    for(int attempt=0;attempt<3;attempt++){
        ULONG size=table->capacity;
        ULONG error=tcp?GetExtendedTcpTable(table->data,&size,FALSE,family,TCP_TABLE_OWNER_PID_ALL,0):
            GetExtendedUdpTable(table->data,&size,FALSE,family,UDP_TABLE_OWNER_PID,0);
        if(error==NO_ERROR)return 1;
        if(error!=ERROR_INSUFFICIENT_BUFFER||size>FILE_CAP)return 0;
        void *next=realloc(table->data,size);if(!next)return 0;
        table->data=next;table->capacity=size;
    }
    return 0;
}
static int all_zero(const void *address,unsigned bytes)
{const unsigned char *p=address;for(unsigned i=0;i<bytes;i++)if(p[i])return 0;return 1;}
/* Snapshot each ownership decision instead of caching reusable UDP ports/PIDs.
 * The kernel table is consulted before image identity; ambiguity is conservative.
 */
static int selected_packet(const void *packet,UINT length,const WINDIVERT_ADDRESS *address)
{
    PWINDIVERT_IPHDR ip=NULL;PWINDIVERT_IPV6HDR ip6=NULL;PWINDIVERT_TCPHDR tcp=NULL;PWINDIVERT_UDPHDR udp=NULL;
    if(!wd_parse(packet,length,&ip,&ip6,NULL,NULL,NULL,&tcp,&udp,NULL,NULL,NULL,NULL)||(!tcp&&!udp)||(!ip&&!ip6))return 0;
    int is_tcp=tcp!=NULL,is_v6=ip6!=NULL,found=0;
    UINT16 source=is_tcp?tcp->SrcPort:udp->SrcPort,destination=is_tcp?tcp->DstPort:udp->DstPort;
    UINT16 local=address->Outbound?source:destination,remote=address->Outbound?destination:source;
    const void *local_addr=is_v6?(address->Outbound?(void *)ip6->SrcAddr:(void *)ip6->DstAddr):
        (address->Outbound?(void *)&ip->SrcAddr:(void *)&ip->DstAddr);
    const void *remote_addr=is_v6?(address->Outbound?(void *)ip6->DstAddr:(void *)ip6->SrcAddr):
        (address->Outbound?(void *)&ip->DstAddr:(void *)&ip->SrcAddr);
    OWNER_TABLE *table=is_tcp?(is_v6?&tcp6:&tcp4):(is_v6?&udp6:&udp4);
    if(!load_table(table,is_v6?AF_INET6:AF_INET,is_tcp))return 0;
    DWORD count=*(DWORD *)table->data;if(count>32768)return 0;
    for(DWORD i=0;i<count;i++){
        DWORD pid=0;int match=0;
        if(is_tcp&&!is_v6){MIB_TCPROW_OWNER_PID *row=&((MIB_TCPTABLE_OWNER_PID *)table->data)->table[i];
            match=(UINT16)row->dwLocalPort==local&&(UINT16)row->dwRemotePort==remote&&
                !memcmp(&row->dwLocalAddr,local_addr,4)&&!memcmp(&row->dwRemoteAddr,remote_addr,4);pid=row->dwOwningPid;
        }else if(is_tcp){MIB_TCP6ROW_OWNER_PID *row=&((MIB_TCP6TABLE_OWNER_PID *)table->data)->table[i];
            match=(UINT16)row->dwLocalPort==local&&(UINT16)row->dwRemotePort==remote&&
                !memcmp(row->ucLocalAddr,local_addr,16)&&!memcmp(row->ucRemoteAddr,remote_addr,16);pid=row->dwOwningPid;
        }else if(!is_v6){MIB_UDPROW_OWNER_PID *row=&((MIB_UDPTABLE_OWNER_PID *)table->data)->table[i];
            match=(UINT16)row->dwLocalPort==local&&(!row->dwLocalAddr||!memcmp(&row->dwLocalAddr,local_addr,4));pid=row->dwOwningPid;
        }else{MIB_UDP6ROW_OWNER_PID *row=&((MIB_UDP6TABLE_OWNER_PID *)table->data)->table[i];
            match=(UINT16)row->dwLocalPort==local&&(all_zero(row->ucLocalAddr,16)||!memcmp(row->ucLocalAddr,local_addr,16));pid=row->dwOwningPid;
        }
        if(match){found=1;if(!selected_pid(pid))return 0;}
    }
    return found;
}
static DWORD WINAPI packet_loop(void *unused)
{
    (void)unused;unsigned char *packet=malloc(65535);if(!packet){InterlockedExchange(&fatal_error,1);SetEvent(stop_event);return 1;}
    UINT length;WINDIVERT_ADDRESS address;
    while(WaitForSingleObject(stop_event,0)!=WAIT_OBJECT_0&&wd_recv(capture,packet,65535,&length,&address)){
        int selected=selected_packet(packet,length,&address);
        if(selected)InterlockedIncrement64(&scope_selected);else InterlockedIncrement64(&scope_passthrough);
        HANDLE destination=selected?capture:pass;
        if(!wd_send(destination,packet,length,NULL,&address)){
            InterlockedExchange(&fatal_error,1);SetEvent(stop_event);break;
        }
    }
    if(WaitForSingleObject(stop_event,0)!=WAIT_OBJECT_0){InterlockedExchange(&fatal_error,1);SetEvent(stop_event);}
    free(packet);return 0;
}
/* Reflection enumerates existing handles as well, so fast engine startup cannot
 * race this check. A live process alone is not proof of an initialized engine. */
static DWORD WINAPI await_engine(void *unused)
{
    (void)unused;char filter[65536];UINT size;WINDIVERT_ADDRESS address;
    while(wd_recv(reflection,filter,sizeof(filter),&size,&address)){
        if(address.Event!=WINDIVERT_EVENT_REFLECT_OPEN||address.Reflect.ProcessId!=engine_pid||
           address.Reflect.Layer!=WINDIVERT_LAYER_NETWORK)continue;
        if(address.Reflect.Priority<=-100||address.Reflect.Priority>=100){
            InterlockedExchange(&fatal_error,1);SetEvent(stop_event);return 1;
        }
        SetEvent(ready_event);return 0;
    }
    return 1;
}
static int append_arg(wchar_t *command,const wchar_t *arg)
{
    size_t used=wcslen(command),length=wcslen(arg);if(used+length*2+4>=CMD_CAP)return 0;
    wchar_t *out=command+used;if(used)*out++=L' ';*out++=L'"';size_t slashes=0;
    for(const wchar_t *p=arg;;p++){
        if(*p==L'\\'){slashes++;continue;}
        if(*p==L'"'||!*p){for(size_t n=0;n<slashes*2;n++)*out++=L'\\';if(*p)*out++=L'\\';}
        else{for(size_t n=0;n<slashes;n++)*out++=L'\\';}
        slashes=0;if(!*p)break;*out++=*p;
    }
    *out++=L'"';*out=0;return 1;
}
static int spawn(const wchar_t *exe,wchar_t *command,PROCESS_INFORMATION *child)
{
    STARTUPINFOW start={0};start.cb=sizeof(start);start.dwFlags=STARTF_USESTDHANDLES;
    start.hStdOutput=GetStdHandle(STD_OUTPUT_HANDLE);start.hStdError=GetStdHandle(STD_ERROR_HANDLE);start.hStdInput=GetStdHandle(STD_INPUT_HANDLE);
    if(!CreateProcessW(exe,command,NULL,NULL,TRUE,CREATE_SUSPENDED|CREATE_NO_WINDOW,NULL,NULL,&start,child))return 0;
    if(!AssignProcessToJobObject(child_job,child->hProcess)){TerminateProcess(child->hProcess,1);CloseHandle(child->hThread);CloseHandle(child->hProcess);return 0;}
    ResumeThread(child->hThread);CloseHandle(child->hThread);child->hThread=NULL;return 1;
}
static BOOL WINAPI on_console(DWORD code)
{(void)code;if(stop_event)SetEvent(stop_event);return TRUE;}
static char *read_filter(const wchar_t *path)
{
    FILE *file=_wfopen(path,L"rb");if(!file)return NULL;
    fseek(file,0,SEEK_END);long size=ftell(file);rewind(file);
    if(size<=0||size>FILE_CAP){fclose(file);return NULL;}
    char *text=calloc((size_t)size+1,1);if(!text){fclose(file);return NULL;}
    if(fread(text,1,(size_t)size,file)!=(size_t)size||memchr(text,0,(size_t)size)){free(text);text=NULL;}
    fclose(file);return text;
}
static int bind_api(const wchar_t *dll)
{
    HMODULE module=LoadLibraryExW(dll,NULL,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);if(!module)return 0;
    wd_open=(void *)GetProcAddress(module,"WinDivertOpen");wd_recv=(void *)GetProcAddress(module,"WinDivertRecv");
    wd_send=(void *)GetProcAddress(module,"WinDivertSend");wd_close=(void *)GetProcAddress(module,"WinDivertClose");
    wd_shutdown=(void *)GetProcAddress(module,"WinDivertShutdown");wd_parse=(void *)GetProcAddress(module,"WinDivertHelperParsePacket");
    return wd_open&&wd_recv&&wd_send&&wd_close&&wd_shutdown&&wd_parse;
}
int wmain(int argc,wchar_t **argv)
{
    if(argc<5||wcscmp(argv[1],L"--rules")||wcscmp(argv[3],L"--")){fprintf(stderr,"scope: invalid invocation\n");return 2;}
    if(!load_rules(argv[2])){fprintf(stderr,"scope: invalid or empty application selection\n");return 2;}
    wchar_t directory[PATH_CAP],winws[PATH_CAP],dll[PATH_CAP],temporary[MAX_PATH],filter_path[MAX_PATH];
    DWORD path_size=GetModuleFileNameW(NULL,directory,PATH_CAP);if(!path_size||path_size>=PATH_CAP)return 3;
    wchar_t *slash=wcsrchr(directory,L'\\');if(!slash)return 3;*slash=0;
    if(swprintf(winws,PATH_CAP,L"%ls\\winws.exe",directory)<0||swprintf(dll,PATH_CAP,L"%ls\\WinDivert.dll",directory)<0)return 3;
    if(!GetTempPathW(MAX_PATH,temporary)||!GetTempFileNameW(temporary,L"zsc",0,filter_path))return 3;
    child_job=CreateJobObjectW(NULL,NULL);stop_event=CreateEventW(NULL,TRUE,FALSE,NULL);
    JOBOBJECT_EXTENDED_LIMIT_INFORMATION limit={0};limit.BasicLimitInformation.LimitFlags=JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
    if(!child_job||!stop_event||!SetInformationJobObject(child_job,JobObjectExtendedLimitInformation,&limit,sizeof(limit)))return 3;
    SetConsoleCtrlHandler(on_console,TRUE);
    int result=1;PROCESS_INFORMATION child={0};HANDLE thread=NULL,ready_thread=NULL;char *filter=NULL;
    wchar_t *command=calloc(CMD_CAP,sizeof(wchar_t));if(!command)goto cleanup;
    if(!append_arg(command,winws))goto cleanup;
    for(int i=4;i<argc;i++)if(!append_arg(command,argv[i]))goto cleanup;
    wchar_t *saved_command=_wcsdup(command);if(!saved_command)goto cleanup;
    wchar_t save_arg[MAX_PATH+32];swprintf(save_arg,MAX_PATH+32,L"--wf-save=%ls",filter_path);
    if(!append_arg(command,save_arg)||!spawn(winws,command,&child)){free(saved_command);goto cleanup;}
    if(WaitForSingleObject(child.hProcess,15000)!=WAIT_OBJECT_0){free(saved_command);goto cleanup;}
    DWORD exit_code=1;GetExitCodeProcess(child.hProcess,&exit_code);CloseHandle(child.hProcess);child.hProcess=NULL;
    if(exit_code||!(filter=read_filter(filter_path))||!bind_api(dll)){free(saved_command);goto cleanup;}
    capture=wd_open(filter,WINDIVERT_LAYER_NETWORK,100,0);
    pass=wd_open("false",WINDIVERT_LAYER_NETWORK,-100,WINDIVERT_FLAG_SEND_ONLY);
    if(capture==INVALID_HANDLE_VALUE||pass==INVALID_HANDLE_VALUE){free(saved_command);goto cleanup;}
    thread=CreateThread(NULL,0,packet_loop,NULL,0,NULL);if(!thread){free(saved_command);goto cleanup;}
    if(!spawn(winws,saved_command,&child)){free(saved_command);goto cleanup;}free(saved_command);
    engine_pid=child.dwProcessId;
    ready_event=CreateEventW(NULL,TRUE,FALSE,NULL);
    reflection=wd_open("true",WINDIVERT_LAYER_REFLECT,0,WINDIVERT_FLAG_SNIFF|WINDIVERT_FLAG_RECV_ONLY);
    if(!ready_event||reflection==INVALID_HANDLE_VALUE)goto cleanup;
    ready_thread=CreateThread(NULL,0,await_engine,NULL,0,NULL);if(!ready_thread)goto cleanup;
    HANDLE startup_waits[3]={child.hProcess,stop_event,ready_event};
    if(WaitForMultipleObjects(3,startup_waits,FALSE,10000)!=WAIT_OBJECT_0+2)goto cleanup;
    printf("scope: selected applications only; child PID %lu\n",child.dwProcessId);fflush(stdout);
    printf("scope: ready\n");fflush(stdout);
    HANDLE waits[2]={child.hProcess,stop_event};WaitForMultipleObjects(2,waits,FALSE,INFINITE);
    GetExitCodeProcess(child.hProcess,&exit_code);
    result=fatal_error?1:(exit_code==STILL_ACTIVE?0:(int)exit_code);
cleanup:
    if(result)fprintf(stderr,"scope: stopped (Windows error %lu); no global fallback\n",GetLastError());
    /* Stop the engine before removing its ownership gate. */
    if(child_job)TerminateJobObject(child_job,0);
    if(child.hProcess){WaitForSingleObject(child.hProcess,3000);CloseHandle(child.hProcess);}
    if(stop_event)SetEvent(stop_event);
    if(reflection!=INVALID_HANDLE_VALUE&&wd_shutdown)wd_shutdown(reflection,WINDIVERT_SHUTDOWN_RECV);
    if(ready_thread){WaitForSingleObject(ready_thread,3000);CloseHandle(ready_thread);}
    if(reflection!=INVALID_HANDLE_VALUE&&wd_close)wd_close(reflection);
    if(ready_event)CloseHandle(ready_event);
    if(capture!=INVALID_HANDLE_VALUE&&wd_shutdown)wd_shutdown(capture,WINDIVERT_SHUTDOWN_RECV);
    if(thread){WaitForSingleObject(thread,3000);CloseHandle(thread);}
    if(capture!=INVALID_HANDLE_VALUE&&wd_close)wd_close(capture);
    if(pass!=INVALID_HANDLE_VALUE&&wd_close)wd_close(pass);
    if(child_job)CloseHandle(child_job);if(stop_event)CloseHandle(stop_event);
    DeleteFileW(filter_path);free(command);free(filter);
    free(tcp4.data);free(tcp6.data);free(udp4.data);free(udp6.data);
    return result;
}
