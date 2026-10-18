/* Live loopback tests of the production ownership classifier and packet gate. */
#define wmain scope_program_main
#include "scope.c"
#undef wmain
static HANDLE fixture_middle=INVALID_HANDLE_VALUE;
static volatile LONG selected_payload,other_payload;
static DWORD WINAPI fixture_engine(void *unused)
{
    (void)unused;unsigned char bytes[65535];UINT size;WINDIVERT_ADDRESS address;
    while(wd_recv(fixture_middle,bytes,sizeof(bytes),&size,&address)){
        PVOID payload=NULL;UINT length=0;
        wd_parse(bytes,size,NULL,NULL,NULL,NULL,NULL,NULL,NULL,&payload,&length,NULL,NULL);
        if(length==1&&((char *)payload)[0]=='A')InterlockedIncrement(&selected_payload);
        if(length==1&&((char *)payload)[0]=='B')InterlockedIncrement(&other_payload);
        if(!wd_send(fixture_middle,bytes,size,NULL,&address))break;
    }
    return 0;
}
static int client(int family,int tcp,int port,char byte)
{
    SOCKET sock=socket(family,tcp?SOCK_STREAM:SOCK_DGRAM,tcp?IPPROTO_TCP:IPPROTO_UDP);
    DWORD timeout=3000;setsockopt(sock,SOL_SOCKET,SO_RCVTIMEO,(char *)&timeout,sizeof(timeout));
    struct sockaddr_storage storage={0};int size;
    if(family==AF_INET){struct sockaddr_in *p=(void *)&storage;p->sin_family=AF_INET;p->sin_addr.s_addr=htonl(INADDR_LOOPBACK);p->sin_port=htons((u_short)port);size=sizeof(*p);}
    else{struct sockaddr_in6 *p=(void *)&storage;p->sin6_family=AF_INET6;p->sin6_addr=in6addr_loopback;p->sin6_port=htons((u_short)port);size=sizeof(*p);}
    if(connect(sock,(struct sockaddr *)&storage,size)){closesocket(sock);return 1;}
    int ok=send(sock,&byte,1,0)==1;char echo=0;ok=ok&&recv(sock,&echo,1,0)==1&&echo==byte;
    closesocket(sock);return ok?0:1;
}
static int run_child(const wchar_t *path,int family,int tcp,int port,char byte,PROCESS_INFORMATION *child)
{
    wchar_t command[CMD_CAP]={0},arg[32];if(!append_arg(command,path)||!append_arg(command,L"--client"))return 0;
    swprintf(arg,32,L"%d",family);append_arg(command,arg);swprintf(arg,32,L"%d",tcp);append_arg(command,arg);
    swprintf(arg,32,L"%d",port);append_arg(command,arg);swprintf(arg,32,L"%c",byte);append_arg(command,arg);
    STARTUPINFOW start={0};start.cb=sizeof(start);
    return CreateProcessW(path,command,NULL,NULL,FALSE,CREATE_NO_WINDOW,NULL,NULL,&start,child);
}
static int round_trip(SOCKET server,int tcp,const wchar_t *path,int family,int port,char byte)
{
    PROCESS_INFORMATION child={0};if(!run_child(path,family,tcp,port,byte,&child))return 0;
    SOCKET peer=tcp?accept(server,NULL,NULL):server;
    char payload[8];struct sockaddr_storage from;int from_size=sizeof(from);
    int received=tcp?recv(peer,payload,sizeof(payload),0):recvfrom(peer,payload,sizeof(payload),0,(struct sockaddr *)&from,&from_size);
    int ok=received==1&&payload[0]==byte;
    if(ok){if(tcp)send(peer,payload,1,0);else sendto(peer,payload,1,0,(struct sockaddr *)&from,from_size);}
    if(tcp&&peer!=INVALID_SOCKET)closesocket(peer);
    if(WaitForSingleObject(child.hProcess,5000)!=WAIT_OBJECT_0){TerminateProcess(child.hProcess,1);ok=0;}
    DWORD code=1;GetExitCodeProcess(child.hProcess,&code);CloseHandle(child.hProcess);CloseHandle(child.hThread);
    return ok&&code==0;
}
int wmain(int argc,wchar_t **argv)
{
    WSADATA data;if(WSAStartup(MAKEWORD(2,2),&data))return 2;
    if(argc==6&&!wcscmp(argv[1],L"--client"))return client(_wtoi(argv[2]),_wtoi(argv[3]),_wtoi(argv[4]),(char)argv[5][0]);
    if(argc!=4)return 2;
    if(!bind_api(argv[1]))return 3;
    wchar_t self[PATH_CAP];GetModuleFileNameW(NULL,self,PATH_CAP);
    rules.count=1;wcscpy(rules.path[0],self);
    int passed=0,failed=0;
    for(int protocol=0;protocol<4;protocol++){
        int family=protocol<2?AF_INET:AF_INET6,tcp=protocol%2;
        SOCKET server=socket(family,tcp?SOCK_STREAM:SOCK_DGRAM,tcp?IPPROTO_TCP:IPPROTO_UDP);
        DWORD timeout=4000;setsockopt(server,SOL_SOCKET,SO_RCVTIMEO,(char *)&timeout,sizeof(timeout));
        struct sockaddr_storage storage={0};int size,port;
        if(family==AF_INET){struct sockaddr_in *p=(void *)&storage;p->sin_family=AF_INET;p->sin_addr.s_addr=htonl(INADDR_LOOPBACK);size=sizeof(*p);}
        else{struct sockaddr_in6 *p=(void *)&storage;p->sin6_family=AF_INET6;p->sin6_addr=in6addr_loopback;size=sizeof(*p);}
        if(bind(server,(struct sockaddr *)&storage,size)||getsockname(server,(struct sockaddr *)&storage,&size)||(tcp&&listen(server,2))){failed++;closesocket(server);continue;}
        port=family==AF_INET?ntohs(((struct sockaddr_in *)&storage)->sin_port):ntohs(((struct sockaddr_in6 *)&storage)->sin6_port);
        char filter[256];snprintf(filter,sizeof(filter),"loopback and outbound and %s and %s.DstAddr == %s and %s and %s.DstPort == %d",family==AF_INET?"ip":"ipv6",family==AF_INET?"ip":"ipv6",family==AF_INET?"127.0.0.1":"::1",tcp?"tcp":"udp",tcp?"tcp":"udp",port);
        stop_event=CreateEventW(NULL,TRUE,FALSE,NULL);fatal_error=0;selected_payload=other_payload=0;
        capture=wd_open(filter,WINDIVERT_LAYER_NETWORK,100,0);
        fixture_middle=wd_open(filter,WINDIVERT_LAYER_NETWORK,0,0);
        pass=wd_open("false",WINDIVERT_LAYER_NETWORK,-100,WINDIVERT_FLAG_SEND_ONLY);
        if(capture==INVALID_HANDLE_VALUE||fixture_middle==INVALID_HANDLE_VALUE||pass==INVALID_HANDLE_VALUE){failed++;goto next;}
        HANDLE worker=CreateThread(NULL,0,packet_loop,NULL,0,NULL),engine=CreateThread(NULL,0,fixture_engine,NULL,0,NULL);
        int a=round_trip(server,tcp,self,family,port,'A');
        int b=round_trip(server,tcp,argv[2],family,port,'B');
        if(a&&b&&selected_payload>=1&&other_payload==0&&!fatal_error)passed++;else failed++;
        SetEvent(stop_event);wd_shutdown(capture,WINDIVERT_SHUTDOWN_RECV);wd_shutdown(fixture_middle,WINDIVERT_SHUTDOWN_RECV);
        WaitForSingleObject(worker,3000);WaitForSingleObject(engine,3000);CloseHandle(worker);CloseHandle(engine);
next:
        if(capture!=INVALID_HANDLE_VALUE)wd_close(capture);if(fixture_middle!=INVALID_HANDLE_VALUE)wd_close(fixture_middle);if(pass!=INVALID_HANDLE_VALUE)wd_close(pass);
        CloseHandle(stop_event);closesocket(server);
    }
    FILE *file=_wfopen(argv[3],L"wb");
    if(file){fprintf(file,"{\"passed\":%d,\"failed\":%d,\"scope\":\"IPv4/IPv6 TCP/UDP, two separate executable identities, loopback only\"}",passed,failed);fclose(file);}
    WSACleanup();return failed?1:0;
}
