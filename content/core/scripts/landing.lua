-- From a low orbit down to the ground, on a world without air. Start it about a quarter
-- of the way round before the place where you want to come down. Near the ground it looks
-- for a level spot, and goes there if the tanks allow it.
if body.air_height > 0 then
  print(body.name .. " has air. This way down is not for it.")
  return
end
-- An empty stage goes, and the next one is lit. Until it pushes there is nothing to steer with.
local function engine_ready()
  if craft.stage_spent then ship.stage() return false end
  if craft.max_thrust == 0 then error("there is no engine left that pushes", 0) end
  return true
end

wait_until(engine_ready)
ship.gear(true)

-- 1. Slow down until the orbit leads into the ground.
local below = -0.1 * body.radius
if orbit.periapsis > below then
  ship.hold("retrograde")
  wait(20)
  ship.throttle(1)
  wait_until(function() return engine_ready() and orbit.periapsis < below end)
  ship.throttle(0)
  print("On the way down")
end

-- 2. How fast may we sink at this height, and still stop in time? 50 metres up we want to be
-- slow, and sink from there. Counting on 80 % of the engine leaves something for surprises.
local function safe_speed(height)
  local sinking = 1.5 + math.min(height, 50) / 10
  local braking = math.max(0.3, 0.8 * craft.max_acceleration - body.gravity)
  return sinking + math.sqrt(2 * braking * math.max(0, height - 50))
end

-- Fall, and push against the way we are going whenever that is too fast.
ship.hold("surface_retrograde")
while not flight.landed and (flight.height > 600 or flight.horizontal_speed > 15) and flight.height > 40 do
  if engine_ready() then
    local hover = craft.weight / craft.max_thrust -- the throttle that carries us
    local too_fast = flight.surface_speed - safe_speed(flight.height)
    ship.throttle(hover + 2 * too_fast / craft.max_acceleration)
  end
  wait(0.1)
end

-- 3. Where is it level? Look in rings around the place we are drifting to, and take the
-- first good one: near is better than perfect. A spot is a place on the map.
local degree = math.rad(1) * body.radius -- metres in one degree of latitude
local function way_to(spot)
  local east = (spot.longitude - flight.longitude + 540) % 360 - 180
  return east * degree * math.cos(math.rad(flight.latitude)), (spot.latitude - flight.latitude) * degree
end

local function enough_fuel()
  return craft.delta_v > 60 + 2 * (flight.surface_speed + math.sqrt(2 * body.gravity * flight.height))
end

local function look_for_level_ground()
  local east, north = 3 * flight.speed_east, 3 * flight.speed_north
  local best, best_slope
  for _, ring in ipairs({0, 15, 30, 50, 80, 120, 180, 260, 360, 500}) do
    local places = ring == 0 and 1 or 10
    for i = 1, places do
      local angle = 2 * math.pi * i / places + ring
      local e, n = east + ring * math.sin(angle), north + ring * math.cos(angle)
      local slope, rise = ground.look(e, n)
      if slope and rise < flight.height and (not best or slope < best_slope) then
        best, best_slope = {longitude = flight.longitude + e / degree / math.cos(math.rad(flight.latitude)),
          latitude = flight.latitude + n / degree}, slope
      end
    end
    if best and best_slope < 5 then break end
  end
  return best, best_slope
end

-- 4. Go there. The engine points between up and the way we want to be pushed, and the
-- throttle does the rest.
local function fly(sink, speed_east, speed_north, most_tilt)
  local up = body.gravity + (-sink - flight.vertical_speed)
  local east, north = (speed_east - flight.speed_east) / 2, (speed_north - flight.speed_north) / 2
  local side = math.sqrt(east * east + north * north)
  local most = math.max(up, body.gravity / 2) * math.tan(math.rad(most_tilt))
  if side > most then east, north, side = east * most / side, north * most / side, most end
  ship.point(math.deg(math.atan(math.max(up, body.gravity / 2), side)), math.deg(math.atan(east, north)) % 360)
  ship.throttle(up > 0 and math.sqrt(up * up + side * side) / craft.max_acceleration or 0)
end

local spot, slope
if not flight.landed and enough_fuel() then
  spot, slope = look_for_level_ground()
  if spot then
    local east, north = way_to(spot)
    print(string.format("%.0f degrees of slope, %.0f m from here", slope, math.sqrt(east * east + north * north)))
  end
end

while not flight.landed do
  if engine_ready() then
    if spot and not enough_fuel() then
      print("Not enough in the tanks to go on looking")
      spot = nil
    end
    local east, north = 0, 0
    if spot then east, north = way_to(spot) end
    local away = math.sqrt(east * east + north * north)
    -- Sideways no faster than we can stop, and slower the nearer we are.
    local push = body.gravity * 0.3
    local speed = math.min(away / 4, math.sqrt(2 * push * away) * 0.7, 25)
    local ahead = select(2, ground.look(3 * flight.speed_east, 3 * flight.speed_north)) or 0
    local height = flight.height - math.max(0, ahead)
    -- Stay up until the spot is below us.
    local sink = safe_speed(height)
    if away > 4 then sink = math.max(-3, math.min(sink, (height - 25 - away / 4) / 4)) end
    local scale = away > 0 and speed / away or 0
    fly(sink, east * scale, north * scale, flight.height > 15 and 30 or 10)
  end
  wait(0.1)
end
ship.throttle(0)
ship.hold("attitude")
print(string.format("Down on %s, with %.0f m/s left in the tanks", body.name, craft.delta_v))
