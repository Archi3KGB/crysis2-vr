-- Only the authored upstairs switch may respond. Leave the AI and door to the level graph.
function C2VRGouldBell(push)
    local actor=g_localActor
    local bell=System.GetEntityByName("Switch1")
    if not actor or not bell or bell.class~="Switch" or not bell.Properties or not bell.Properties.Sound
     or bell.Properties.Sound.soundTurnOnSound~="Sounds/l_warehouse:scripts:door_bell" then return end
    local p=bell:GetWorldPos()
    local a=actor:GetWorldPos()
    if math.abs(p.x-111.35668)>.025 or math.abs(p.y-365.38354)>.025 or math.abs(p.z-74.658913)>.025
     or a.x<=p.x or (p.x-a.x)^2+(p.y-a.y)^2>1.35^2 or math.abs(p.z-a.z)>2 then return end
    if bell.usable==0 or bell.usable==false or not bell.IsUsable or not bell.OnUsed then return end
    local use=bell:IsUsable(actor)
    if type(use)~="number" or use<=0 then return end
    if push then
     local before=bell:GetState()
     bell:OnUsed(actor,use)
     System.LogAlways("[VRBell] pressed "..tostring(before).." -> "..tostring(bell:GetState()))
    else
     System.LogAlways("[VRBell] ready "..tostring(_time))
    end
end
