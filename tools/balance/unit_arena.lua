-- Each row is an actor and count for each side, starting gap and orientation.
local cases = FIXTURES
local ix, current, left, right, ownerA, ownerB, objective, started
local function team(actor, count, x, owner)
    local units = {}
    for n=1,count do
        local col = x + (x < 48 and -1 or 1) * math.floor((n - 1) / 7)
        local row = 48 + (n - 1) % 7 - math.floor(math.min(7, count) / 2)
        units[n] = Actor.Create(actor, true, { Owner = owner, Location = CPos.New(col, row) })
    end
    return units
end
local function state(group)
    local count, hp, hurt = 0, 0, false
    for _,u in ipairs(group) do
        if u.IsDead or not u.IsInWorld then
            hurt = true
        else
            count = count + 1
            hp = hp + u.Health
            if u.Health < u.MaxHealth then hurt=true end
        end
    end
    return count,hp,hurt
end
-- Destroy queues an activity. Count the live actors we actually observed,
-- including spawned units and neutral creeps anywhere on the map.
local function clearField()
    local remaining=0
    for _,u in ipairs(Map.ActorsInWorld) do
        if u.IsInWorld and not u.IsDead and u.HasProperty("Health") then
            remaining=remaining+1
            u.Stop()
            u.Destroy()
        end
    end
    return remaining
end
local firstA,firstB
local function begin()
    ix=ix+1
    if ix > #cases then
        ownerA.MarkFailedObjective(objective)
        return
    end
    local c=cases[ix]
    local x1=48-c[5]*c[6]/2
    local x2=48+c[5]*c[6]/2
    left=team(c[1],c[2],x1,ownerA)
    right=team(c[3],c[4],x2,ownerB)
    firstA=-1
    firstB=-1
    Trigger.AfterDelay(1,function()
        for _,u in ipairs(left) do if not u.IsDead then u.AttackMove(CPos.New(x2,48)) end end
        for _,u in ipairs(right) do if not u.IsDead then u.AttackMove(CPos.New(x1,48)) end end
        started=DateTime.GameTime
        current=true
    end)
end
-- Require two empty snapshots five ticks apart. Start the checks inside the
-- existing wait, so a clean arena keeps its original round timing. Boundary
-- #cases+1 certifies cleanup after the last result, before ending the mission.
local checkInterval, maxChecks = 5, 22
local function waitForClear(delay)
    local boundary=ix+1
    local previous, checks=nil,0
    local function check()
        local remaining=clearField()
        checks=checks+1
        if previous==0 and remaining==0 then
            print("ARENA_CLEAN "..boundary..","..previous..","..remaining)
            begin()
        elseif checks>=maxChecks then
            print("ARENA_UNCLEARED "..boundary..","..previous..","..remaining)
            ownerA.MarkFailedObjective(objective)
        else
            previous=remaining
            Trigger.AfterDelay(checkInterval,check)
        end
    end
    Trigger.AfterDelay(delay-checkInterval,check)
end

WorldLoaded=function()
    ownerA=Player.GetPlayer("Player")
    ownerB=Player.GetPlayer("Opponent")
    objective=ownerA.AddPrimaryObjective("Measure combat outcomes.")
    ix=0
    waitForClear(10)
end
Tick=function()
    if not current then return end
    local a,ha,hurtA=state(left)
    local b,hb,hurtB=state(right)
    local t=DateTime.GameTime-started
    if hurtA and firstA<0 then firstA=t end
    if hurtB and firstB<0 then firstB=t end
    if a==0 or b==0 or t>=1250 then
        print("ARENA "..ix..","..t..","..a..","..b..","..ha..","..hb..","..firstA..","..firstB)
        current=false
        clearField()
        waitForClear(250)
    end
end
