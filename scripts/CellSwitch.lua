-- Called for an authored switch in focus. Mission state always wins.
function C2VRPanel(name,push,side)
 local actor=g_localActor
 local e=System.GetEntityByName(name)
 if not actor or not e or e.class~="Switch" or not e.IsUsable or not e.OnUsed then return end
 local hidden=e:IsHidden()
 if hidden==true or hidden==1 then return end
 local p=e:GetWorldPos()
 local a=actor:GetWorldPos()
 if (a.x-p.x)^2+(a.y-p.y)^2>1.65^2 or math.abs(a.z-p.z)>2 then return end
 local use=e:IsUsable(actor)
 if e.usable==0 or e.usable==false or type(use)~="number" or use<=0 then return end
 -- The Roosevelt return lift and EMP power switch both start their required use in TurnedOn.
 if e:GetState()=="TurnedOn" and not string.match(name,"^ElevatorSwitch") and name~="PowerSwitch" then return end
 if push then
    e:OnUsed(actor,use)
    System.LogAlways("[VRCell] pressed "..tostring(e:GetState()).." "..side.." "..name)
 else
    System.LogAlways("[VRCell] ready "..name)
 end
end
