using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    // Local replay only. No campaign process and no headset required.
    private static int ReviewSmaaXr(nint instance,nint session,nint device,nint context,nint local,string file)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VRLAB_TEST_ID")))
            throw new InvalidOperationException("Needs an isolated lab runner.");
        var data=LoadPair(file,out int width,out int height);
        SwapRedBlue(data);
        var info=new SwapchainInfo { Type=9, Usage=0x10, Format=29, Samples=1, Width=(uint)width,
            Height=(uint)height,Faces=1,ArraySize=1,Mips=1 };
        Check(xrCreateSwapchain(session,&info,out var chain),"create stereo replay",instance);
        nint input=0;
        try
        {
            Check(xrEnumerateSwapchainImages(chain,0,out uint count,null),"list replay images",instance);
            if(count==0 || count>64)throw new InvalidDataException();
            SwapImage* images=stackalloc SwapImage[(int)count];
            for(int i=0;i<count;i++) images[i]=new(){Type=1000027001};
            Check(xrEnumerateSwapchainImages(chain,count,out count,images),"read replay images",instance);
            input=ReviewTexture(device,width,height,28,8);
            ReviewUpload(context,input,data,width);
            using var aa = new StereoSmaa(device,context,width,height,28);
            using var old=new SceneSharpening(device,context,input,(uint)width,(uint)height);
            EyeView* eyes=stackalloc EyeView[2];
            ProjectionView* projections=stackalloc ProjectionView[2];
            ProjectionLayer layer=new(){Type=35,Space=local,Count=2,Views=projections};
            nint ptr=(nint)(&layer);
            byte* events=stackalloc byte[4096];
            bool ready=false;
            var start=Environment.TickCount64;
            int submitted=0;
            while(Environment.TickCount64-start<30000)
            {
                new Span<byte>(events,4096).Clear();*(int*)events=16;
                if(xrPollEvent(instance,events)==0)
                {
                    var evt=(SessionEvent*)events;
                    if(evt->Type==18 && evt->Session==session)
                    {
                        if(evt->State==2)
                        {
                            BeginInfo begin=new(){Type=10,Configuration=2};
                            Check(xrBeginSession(session,&begin),"begin replay",instance);ready=true;
                        }
                        if(evt->State==6)
                        {
                            Check(xrEndSession(session),"end replay",instance);
                            Console.WriteLine($"Submitted {submitted} paired frames to the isolated runtime.");
                            return submitted>=7?0:1;
                        }
                        if(evt->State is 7 or 8)return submitted>=7?0:1;
                    }
                    continue;
                }
                if(!ready){Thread.Sleep(1);continue;}
                FrameState frame=new(){Type=44};
                FrameInfo wait=new(){Type=33},beginInfo=new(){Type=46};
                Check(xrWaitFrame(session,(nint)(&wait),&frame),"wait replay",instance);
                Check(xrBeginFrame(session,(nint)(&beginInfo)),"frame replay",instance);
                EndInfo end=new(){Type=12,DisplayTime=frame.DisplayTime,BlendMode=1};
                if(frame.ShouldRender!=0)
                {
                    ViewLocateInfo locate=new(){Type=6,Configuration=2,DisplayTime=frame.DisplayTime,Space=local};
                    ViewState state=new(){Type=11};
                    eyes[0]=eyes[1]=new(){Type=7};
                    Check(xrLocateViews(session,&locate,&state,2,out uint n,eyes),"replay eye geometry",instance);
                    if(n!=2 || (state.Flags&3)!=3)throw new InvalidDataException("Invalid views.");
                    for(int i=0;i<2;i++)
                    {
                        var e=eyes[i];
                        projections[i]=new(){Type=48,Pose=e.Pose,Left=e.Left,Right=e.Right,Up=e.Up,Down=e.Down,
                            Image=new(){Swapchain=chain, X=(1-i)*width/2, Width=width/2,Height=height}};
                    }
                    FrameInfo acquire=new(){Type=55};
                    Check(xrAcquireSwapchainImage(chain,&acquire,out uint index),"acquire replay",instance);
                    WaitImage waitImage=new(){Type=56,Timeout=long.MaxValue};
                    Check(xrWaitSwapchainImage(chain,&waitImage),"wait image",instance);
                    try
                    {
                        var image=images[index].Texture;
                        int phase=Math.Max(0,submitted-1);
                        switch(phase)
                        {
                            case 0:case 5:old.CopySharpened(image);break;
                            case 1:case 4:aa.Render(input,image,0);break;
                            default:aa.Render(input,image,100);break;
                        }
                        Console.WriteLine($"Replay {submitted} phase {phase} display {frame.DisplayTime}");
                    }
                    finally
                    {
                        FrameInfo release=new(){Type=57};
                        Check(xrReleaseSwapchainImage(chain,&release),"release replay",instance);
                    }
                    end.LayerCount=1;end.Layers=(nint)(&ptr);
                }
                Check(xrEndFrame(session,&end),"submit replay",instance);
                if(end.LayerCount>0 && ++submitted==7)
                    Check(xrRequestExitSession(session),"complete replay",instance);
            }
            return 2;
        }
        finally{if(input!=0)Marshal.Release(input);xrDestroySwapchain(chain);}
    }
}
