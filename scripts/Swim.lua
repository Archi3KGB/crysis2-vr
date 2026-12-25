-- Called from the campaign update. Reacquire the player after each level or checkpoint.
local previous,wet
function C2VRSampleWater()
    local player=g_localActor
    if not player or not player.actor or not player.actor.IsSwimming then return end
    local state=player.actor:IsSwimming()
    local swimming=state==true or state==1
    if previous~=player then
        previous=player
        System.LogAlways("[VRSwim] player ready")
    end
    if swimming then
        local p=player:GetWorldPos()
        local h=player:GetBonePos("Bip01 Head")
        local surface=CryAction.GetWaterInfo(p)
        local depth=0
        if h and type(surface)=="number" and math.abs(h.z-p.z)<3 then depth=surface-h.z end
        System.LogAlways("[VRWater] "..math.floor(depth*100).." 0")
    elseif wet then
        System.LogAlways("[VRWater] dry")
    end
    wet=swimming
end
