EXTERN MotionLaunch:PROC
EXTERN MotionPreview:PROC
.code
; Local QA build only. Preserve the engine arguments and supply their owning mode.
LaunchAdapter PROC FRAME
 sub rsp,38h
 .allocstack 38h
 .endprolog
 mov eax,[rsp+60h]
 mov [rsp+20h],eax
 mov [rsp+28h],r13
 call MotionLaunch
 add rsp,38h
 ret
LaunchAdapter ENDP
PreviewAdapter PROC FRAME
 sub rsp,68h
 .allocstack 68h
 .endprolog
 offn = 20h
 REPT 7
 mov rax,[rsp+70h+offn]
 mov [rsp+offn],rax
 offn = offn+8
 ENDM
 mov [rsp+58h],rdi
 call MotionPreview
 add rsp,68h
 ret
PreviewAdapter ENDP
END
