static DWORD flightId;
static ULONGLONG flightTick,flightLast;
static void TraceFlight(ULONGLONG now){
 if(!flightId || now<flightTick || now-flightTick>425 || now==flightLast)return;
 flightLast=now;
 unsigned char* action=(unsigned char*)GetModuleHandleA("CryAction.dll");
 ULONG_PTR env,sys;
 if(!action||!SafePeek(action+0x4E2B68,&env)||!env||!SafePeek((void*)(env+0x98),&sys)||!sys)return;
 void* entity=((void*(*)(void*,DWORD))(*(ULONG_PTR**)sys)[10])((void*)sys,flightId);
 if(!entity||*(void**)entity!=g_rifleEntities+0xC9680){flightId=0;return;}
 const float* p=((RifleEntityWorld)(g_rifleEntities+0x7970))(entity);
 if(!p)return;
 char line[164];int count=sprintf(line,"Flight %u dt=%u position=%.4f,%.4f,%.4f\n",flightId,(unsigned)(now-flightTick),p[3],p[7],p[11]);
 AppendTextFile("quest_movement.txt",line,count);
}
