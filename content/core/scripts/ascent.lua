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
    local way = math.deg(math.atan(flight.vertical_speed, flight.horizontal_speed))
    local most = math.min(20, 86000 / flight.dynamic_pressure)
    pitch = math.max(way - most, math.min(way + most, pitch))
  end
  return pitch
end

-- 1. Up. Not too fast: a push of 1.9 times our weight is plenty.
if craft.stage_fuel == 0 then ship.stage() end
while (orbit.apoapsis or 0) < orbit_height do
  local weight = craft.mass * body.gravity
  local nearly_there = 0.05 + (orbit_height * 1.01 - (orbit.apoapsis or 0)) / 4000
  ship.throttle(math.min(1, 1.9 * weight / craft.max_thrust, nearly_there))
  ship.point(climb_angle(), heading)
  if craft.stage_spent then ship.stage() end
  wait(0.1)
end
ship.throttle(0)
print(string.format("High enough: %.0f km. Coasting.", orbit.apoapsis / 1000))

-- 2. At the top, sideways, until we fall round the world instead of down to it.
local function speed_missing()
  return math.sqrt(body.mu / (body.radius + flight.altitude)) - flight.orbital_speed
end
ship.point(0, heading)
wait_until(function()
  local burn_time = speed_missing() / craft.max_acceleration
  return orbit.time_to_apoapsis < burn_time * 0.55 + 2 or flight.vertical_speed < 0
end)
while orbit.periapsis < orbit_height - 5000 and orbit.apoapsis < orbit_height * 3 do
  -- Falling a little? Nose up a little.
  ship.point(math.max(-20, math.min(30, -flight.vertical_speed / 3)), heading)
  ship.throttle(math.max(0.1, math.min(1, speed_missing() / craft.max_acceleration)))
  if craft.stage_spent then ship.stage() end
  wait(0.1)
end
ship.throttle(0)
ship.hold("prograde")
print(string.format("In orbit: %.0f by %.0f km", orbit.periapsis / 1000, orbit.apoapsis / 1000))
