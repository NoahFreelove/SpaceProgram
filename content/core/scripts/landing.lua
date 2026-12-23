-- From a low orbit down to the ground with the engine, on a world with little air or none.
-- Start it about a quarter of the way round before the place where you want to come down.
-- Near the ground it looks for a level spot, and goes there if the tanks allow it.
if flight.landed then
  print("We are on the ground already.")
  return
end
if body.air_density > 0.3 then
  print("The air of " .. body.name .. " is thick. Take the landing with parachutes.")
  return
end
-- An empty stage goes, and the next one is lit. Until it pushes there is nothing to steer with.
local dropped = false -- has something of ours just fallen to the ground below?
local function engine_ready()
  if craft.stage_spent then
    ship.stage()
    dropped = flight.height < 3000
    return false
  end
  if craft.max_thrust == 0 then error("there is no engine left that pushes", 0) end
  return true
end

wait_until(engine_ready)

-- 1. Slow down until the orbit leads into the ground.
local below = -0.1 * body.radius
local function goes_down()
  return orbit.periapsis == nil or orbit.periapsis < below and orbit.apoapsis < math.huge
end
local function leave_orbit()
  if goes_down() then return end
  ship.hold("retrograde")
  wait(20)
  ship.throttle(1)
  wait_until(function() return engine_ready() and goes_down() end)
  ship.throttle(0)
  print("On the way down")
end
leave_orbit()

-- 2. How fast may we sink at this height, and still stop in time? 50 metres up we want to be
-- slow, and sink from there. Counting on 80 % of the engine leaves something for surprises,
-- and even a strong one does not stop at the last moment: there should be time to look round.
local function safe_speed(height)
  local sinking = 1.5 + math.min(height, 50) / 10
  local braking = math.max(0.3, 0.8 * craft.max_acceleration - body.gravity)
  local above = math.max(0, height - 50)
  return sinking + math.min(math.sqrt(2 * braking * above), above / 15)
end

-- Later we lean over by up to 20 degrees to go sideways. That pushes with so many m/s2, and
-- what we cannot stop that way in 20 seconds is still too fast.
local lean = 0.35
local push = lean * body.gravity
local slow = math.max(1, math.min(10, 20 * push))

-- What counts is the height above the highest ground on the way.
local function height_ahead(seconds)
  local height = flight.height
  for part = 1, 2 do
    local time = seconds * part / 2
    local _, rise = ground.look(flight.speed_east * time, flight.speed_north * time)
    if rise then height = math.min(height, flight.height - rise) end
  end
  return height
end

-- Fall, and push against the way we are going whenever that is too fast. Among hills and
-- still fast over the ground is too fast at any height.
while not flight.landed and (flight.height > 600 or flight.horizontal_speed > slow) and flight.height > 40 do
  if flight.height > 600 then leave_orbit() end -- boosters do not stop when we want them to
  if craft.parachutes > 0 and craft.parachute_state == "safe" and flight.height < 8000 then
    ship.parachutes() -- in thin air they only help
  end
  ship.hold("surface_retrograde")
  if engine_ready() then
    local hover = craft.weight / craft.max_thrust -- the throttle that carries us
    local time_to_stop = flight.surface_speed / craft.max_acceleration
    local too_fast = flight.surface_speed - safe_speed(height_ahead(time_to_stop))
    if flight.height < 600 then too_fast = math.max(too_fast, flight.horizontal_speed - slow / 2) end
    ship.throttle(hover + 2 * too_fast / craft.max_acceleration)
  end
  wait(0.1)
end

-- A craft takes some seconds to swing its nose over. Where nothing weighs much there is time.
local swing = body.gravity < 0.3 and 10 or 4

-- 3. Where is it level? Look in rings around the place we are drifting to. 40 metres more
-- on the way are worth one degree less at the end of it, and more degrees than 7 are worth
-- a long way: that is where narrow craft fall over. A spot is a place on the map.
local degree = math.rad(1) * body.radius -- metres in one degree of latitude
local function way_to(spot)
  local east = (spot.longitude - flight.longitude + 540) % 360 - 180
  return east * degree * math.cos(math.rad(flight.latitude)), (spot.latitude - flight.latitude) * degree
end

local function needed()
  return 60 + 2 * (flight.surface_speed + math.sqrt(2 * body.gravity * flight.height))
end

-- Nobody comes down to the metre, so the ground beside a spot counts as well.
local function steepest_near(east, north)
  local slope, rise, latitude, longitude = ground.look(east, north)
  for _, step in ipairs({{4, 0}, {-2, 3}, {-2, -3}}) do
    slope = math.max(slope or 90, ground.look(east + step[1], north + step[2]) or 90)
  end
  return slope, rise, {latitude = latitude, longitude = longitude}
end

local function trouble(slope, ring)
  return slope + 4 * math.max(0, slope - 7) + ring / 40
end

local function look_for_level_ground(nearest)
  local east, north = swing * flight.speed_east, swing * flight.speed_north
  local best, best_slope, least
  for _, ring in ipairs({0, 15, 30, 50, 80, 120, 180, 260, 360, 500, 700, 1000, 1400, 2000}) do
    if best and (best_slope < 3 or trouble(0, ring) > least) then break end
    local places = ring < nearest and 0 or ring == 0 and 1 or ring < 200 and 10 or 20
    for i = 1, places do
      local angle = 2 * math.pi * i / places + ring
      local e, n = east + ring * math.sin(angle), north + ring * math.cos(angle)
      local slope = ground.look(e, n)
      if slope and (not best or trouble(slope, ring) < least) then
        local all_round, rise, place = steepest_near(e, n)
        if rise and rise < flight.height and (not best or trouble(all_round, ring) < least) then
          best, best_slope, least = place, all_round, trouble(all_round, ring)
        end
      end
    end
  end
  return best, best_slope
end

-- 4. Go there. The engine points between up and the way we want to be pushed, and the
-- throttle does the rest. While the nose swings over, the craft is still pushed the old way.
-- That counts, or it would go to and fro and never stop.
local function fly(sink, speed_east, speed_north)
  local up = body.gravity + (-sink - flight.vertical_speed)
  local now = craft.thrust / craft.mass * math.cos(math.rad(flight.pitch)) * swing / 2
  local heading = math.rad(flight.heading)
  local east = (speed_east - flight.speed_east - now * math.sin(heading)) / swing
  local north = (speed_north - flight.speed_north - now * math.cos(heading)) / swing
  local side = math.sqrt(east * east + north * north)
  local most = flight.height > 15 and push or push / 2
  if side > most then east, north, side = east * most / side, north * most / side, most end
  up = math.max(up, side / lean)
  ship.point(math.deg(math.atan(math.max(up, body.gravity / 2), side)), math.deg(math.atan(east, north)) % 360)
  ship.throttle(math.sqrt(up * up + side * side) / craft.max_acceleration)
end

ship.gear(true)

-- A stage that would run dry on the last metres goes now, if the next ones can do without it.
if craft.stages > 0 and craft.stage_delta_v < needed() and craft.delta_v - craft.stage_delta_v > needed() then
  ship.stage()
  dropped = true
end

local spot, slope
local function choose_spot()
  ship.hold("up")
  ship.throttle(craft.weight / craft.max_thrust)
  spot, slope = look_for_level_ground(dropped and 50 or 0) -- not on top of our own stage
  dropped = false
  if spot then
    local east, north = way_to(spot)
    print(string.format("%.0f degrees of slope, %.0f m from here", slope, math.sqrt(east * east + north * north)))
  end
end

local looked = false

while not flight.landed do
  if engine_ready() then
    if craft.delta_v < needed() then
      if spot then print("Not enough in the tanks to go on looking") end
      spot = nil
    elseif dropped or not looked then
      looked = true
      choose_spot()
    end
    local east, north = 0, 0
    if spot then east, north = way_to(spot) end
    local away = math.sqrt(east * east + north * north)
    -- Sideways no faster than we can stop, and slower the nearer we are.
    local speed = math.min(away / (3 * swing), math.sqrt(push * away) / 2, 25)
    local height = height_ahead(swing)
    -- Stay up until the spot is below us and stands still.
    local sink = safe_speed(height)
    if height > 15 and (away > 2 or flight.horizontal_speed > 0.7) then
      sink = math.max(-3 - speed, math.min(sink, (height - 25 - away / 4) / 4))
    end
    local scale = away > 0 and speed / away or 0
    fly(sink, east * scale, north * scale)
  end
  wait(0.1)
end
ship.throttle(0)
ship.hold("attitude")
print(string.format("Down on %s, with %.0f m/s left in the tanks", body.name, craft.delta_v))
