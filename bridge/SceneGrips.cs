using System.Numerics;

internal static unsafe partial class Program
{
    // Per-hand edge routing only for the private campaign scenery experiment.
    // Continue publishing raw finger travel even when a grip is consumed.
    private struct SceneryGrip
    {
        private bool opened, claimed;
        private long since, last;
        public bool Consumed {get;private set;}
        private PauseCarry resume;
        public bool Claimed => claimed;
        public bool Update(long now, bool live, bool down, bool canStart, bool near, bool attached)
        {
            if(!live)
            {
                opened=false;
                if(claimed && !resume.Pending)resume.Suspend();
                return claimed;
            }
            if(last!=0 && (now<last || now-last>180))
            {
                opened=false;
                if(claimed)resume.Suspend();
            }
            last=now;
            if (resume.Pending)
            {
                var step=resume.Poll(true,down,now);
                if(step is CarryStep.Wait or CarryStep.Show)return true;
                if(step==CarryStep.Cancel)claimed=false;
            }
            if(!down){opened=true;claimed=Consumed=false;return false;}
            if(opened && canStart && near && !claimed) {claimed=Consumed=true;since=now;}
            opened=false;
            if(claimed && attached)since=now;
            if(claimed && !attached && now-since>240)claimed=false;
            return claimed;
        }
    }

    private sealed class SceneGrips
    {
        private SceneryGrip left, right;
        public uint Request {get;private set;}
        public int Hint {get;private set;}
        private uint priorPress;
        private uint targets;
        // Live controllers and PC replay share the same rules for focused props.
        public static bool PromptAllows(uint contact,CampaignPrompt prompt) =>
            (contact&0x10000000)!=0 && (prompt==CampaignPrompt.Pickup || prompt==CampaignPrompt.Use);
        public void PollScene(long now,uint contact, bool lv,bool rv,bool lf,bool rf,bool l,bool r,CampaignPrompt prompt)
        {
            int before=Hint;
            bool matched=PromptAllows(contact,prompt);
            bool mayGrab=prompt==CampaignPrompt.Grab || !QuestMovement.HasGripInteraction(prompt) || matched;
            Poll(now,contact,lv,rv,lf && mayGrab,rf && mayGrab,l,r);
            if(matched && Hint!=0) Hint|=16;
            if(before!=Hint)
                Console.WriteLine($"Scene hint tick={now} shown={Hint} prompt={prompt} left={lf} right={rf} contact={contact&255}");
        }
        public bool Left => left.Consumed;
        public bool Right => right.Consumed;
        public void Suspend()
        {
            left.Update(0,false,false,false,false,false);
            right.Update(0,false,false,false,false,false);
            Request=0;Hint=0;priorPress=0;
        }
        public void Poll(long now,uint contact,bool leftValid,bool rightValid,
                         bool allowLeft,bool allowRight,bool leftPressed,bool rightPressed)
        {
            uint raw=(leftPressed?1u:0)|(rightPressed?2u:0);
            uint valid=(leftValid?1u:0)|(rightValid?2u:0);
            uint free=(allowLeft?1u:0)|(allowRight?2u:0);
            bool l=left.Update(now,leftValid,leftPressed,allowLeft,(contact&1)!=0,(contact&4)!=0);
            bool r=right.Update(now,rightValid,rightPressed,allowRight,(contact&2)!=0,(contact&8)!=0);
            uint changed=(l?1u:0)|(r?2u:0)|(leftValid?4u:0)|(rightValid?8u:0);
            if(!l)targets&=~(1023u<<8);
            else if((Request&1)==0)targets=(targets&~(1023u<<8))|(contact&(1023u<<8));
            if(!r)targets&=~(1023u<<18);
            else if((Request&2)==0)targets=(targets&~(1023u<<18))|(contact&(1023u<<18));
            int choices=(int)(contact & valid & free & ~raw & 3);
            if((contact&16)!=0 && (choices&1)!=0)Hint=5;
            else if((contact&32)!=0 && (choices&2)!=0)Hint=6;
            else if(choices!=0)Hint=choices;
            else Hint=(contact&0x1000000c)!=0 || (changed&3)!=0 ? 8:0;
            if(priorPress!=raw || ((Request^changed)&3)!=0)
                Console.WriteLine($"Scene grips tick={now} left={l} right={r} request={raw} valid={valid} free={free} contact={contact&255} target={(contact>>8)&1023}/{(contact>>18)&1023} hint={Hint}");
            priorPress=raw;
            Request=changed|targets;
        }
    }
}
