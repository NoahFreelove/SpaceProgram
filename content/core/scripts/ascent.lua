-- From the launch pad into a low, round orbit.
-- These two are yours to change: how high, in metres, and which way. 90 is east,
-- the way the world turns, and that is worth a few hundred metres a second.
local orbit_height = body.air_height + 15000
local heading = 90

-- How steeply to climb: straight up at first, and nearly level where the air ends.
local function climb_angle()
  local share = (flight.altitude - 500) / math.max(10000, 0.65 * body.air_height)
  local pitch = 90 - 87 * math.sqrt(math.max(0, math.min(1, share)))
  -- In thick air the nose has to stay close to the way we are going, or the wind breaks us.
  if flight.dynamic_pressure > 3000 then
    local most = math.min(20, 86000 / flight.dynamic_pressure)
    pitch = math.max(flight.climb_angle - most, math.min(flight.climb_angle + most, pitch))
  end
  return pitch
end

-- An empty stage goes, and the next one is lit. Until it pushes there is nothing to steer with.
local function engine_ready()
  if craft.stage_spent then ship.stage() return false end
  if craft.max_thrust == 0 then error("there is no engine left that pushes", 0) end
  return true
end

-- 1. Up, and not too fast: a push of 1.9 times our weight is plenty.
while (orbit.apoapsis or 0) < orbit_height do
  if engine_ready() then
    local nearly_there = 0.05 + (orbit_height * 1.01 - (orbit.apoapsis or 0)) / 4000
    ship.throttle(math.min(1.9 * craft.weight / craft.max_thrust, nearly_there))
  end
  ship.point(climb_angle(), heading)
  wait(0.1)
end
ship.throttle(0)
print(string.format("High enough: %.0f km. Coasting.", orbit.apoapsis / 1000))

-- 2. At the top, sideways, until we fall round the world instead of down to it.
local function speed_missing()
  return math.sqrt(body.mu / (body.radius + flight.altitude)) - flight.orbital_speed
end
ship.point(0, heading)
wait_until(engine_ready)
wait_until(function()
  local burn_time = speed_missing() / craft.max_acceleration
  return orbit.time_to_apoapsis < burn_time * 0.55 + 2 or flight.vertical_speed < 0
end)
while orbit.periapsis < orbit_height - 5000 and orbit.apoapsis < orbit_height * 3 do
  -- Falling a little? Nose up a little.
  ship.point(math.max(-20, math.min(30, -flight.vertical_speed / 3)), heading)
  if engine_ready() then ship.throttle(math.max(0.1, speed_missing() / craft.max_acceleration)) end
  wait(0.1)
end
ship.throttle(0)
ship.hold("prograde")
print(string.format("In orbit: %.0f by %.0f km", orbit.periapsis / 1000, orbit.apoapsis / 1000))
