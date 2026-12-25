-- Independent prop ownership. Loaded on first contact.
if C2VRCarry then C2VRCarry(1,"") C2VRCarry(2,"") end
local held={}
local function trace(s) System.LogAlways("[SceneHands] "..s) end
local function live(s)
    local e=System.GetEntityByName(s.name)
    if e and e.id==s.id then return e end
end
local function drop(h,s,why)
    if not s or held[h]~=s then return end
    held[h]=nil
    local e=live(s)
    if e then
        local at=e:GetWorldPos()
        local p={x=at.x,y=at.y,z=at.z}
        local angles=e:GetWorldAngles()
        e:EnablePhysics(true)
        -- Resuming a sleeping rigid body otherwise restores its pre-grab transform.
        e:SetWorldPos({x=p.x,y=p.y,z=p.z+.006})
        e:SetWorldPos(p)
        e:SetWorldAngles(angles)
        e:AwakePhysics(1)
        trace(why.." "..h.." "..s.name)
    end
end
local function watch(h,s)
    local frame=s.frame
    Script.SetTimer(1400,function()
        if held[h]~=s then return end
        if s.frame==frame or not live(s) then drop(h,s,"timeout") else watch(h,s) end
    end)
end
local function allowed(e)
    if not e or not e.id or (e.class~="RigidBodyEx" and e.class~="DestroyableObject") then return false end
    local prop=e.Properties or {}
    local model=string.lower(prop.object_Model or "")
    if not (string.find(model,"medcl_tray") or string.find(model,"medcl_bowl") or
        string.find(model,"strfrn_papercup") or string.find(model,"strfrn_cans") or
        string.find(model,"strfrn_toy") or string.find(model,"strfrn_shoe") or
        string.find(model,"store_merchandise") or string.find(model,"waterbottle") or
        string.find(model,"plate_")) then return false end
    if prop.bMissionCritical==1 or prop.bHeavyObject==1 or prop.bInteractLargeObject==1 then return false end
    if e:IsHidden() or e:GetParent() then return false end
    return true
end
function C2VRCarry(h,name,x,y,z,ax,ay,az,from)
    if h~=1 and h~=2 then return end
    local s=held[h]
    if name=="" then drop(h,s,"released") return end
    local e=System.GetEntityByName(name)
    if s and (not e or e.id~=s.id or s.name~=name) then drop(h,s,"expired") return end
    if not s then
        local other=held[3-h]
        if e and other and other.id==e.id then
            if from~=3-h or other.name~=name then return end
            held[from]=nil
            trace("transfer "..from.." to "..h.." "..name)
        else
            if not allowed(e) then return end
            e:EnablePhysics(false)
        end
        s={id=e.id,name=name,frame=0}
        held[h]=s
        watch(h,s)
        trace("acquired "..h.." "..name)
    end
    s.frame=s.frame+1
    e:SetWorldPos({x=x,y=y,z=z})
    if e.SetWorldAngles then e:SetWorldAngles({x=ax,y=ay,z=az}) end
end
trace("ready")
