-- From a low orbit down to the ground, on a world without air.
if body.air_height > 0 then
  print(body.name .. " has air. This way down is not for it.")
  return
end
ship.gear(true)

-- 1. Slow down until the orbit leads into the ground.
if orbit.periapsis > -0.1 * body.radius then
  ship.hold("retrograde")
  wait(20)
  while orbit.periapsis > -0.1 * body.radius do
    ship.throttle(1)
    if craft.stage_spent then ship.stage() end
    wait(0.1)
  end
  ship.throttle(0)
  print("On the way down")
end

-- How fast we may still be at this height, to be able to stop in time.
-- It counts on 80 % of the engine, so there is something left for surprises.
local function safe_speed()
  local braking = 0.8 * craft.max_acceleration - body.gravity
  return math.sqrt(2 * math.max(0.3, braking) * math.max(0, flight.height - 2)) + 1.5
end

-- 2. Fall, and brake against the way we are going whenever we are too fast.
while not flight.landed do
  local speed = flight.surface_speed
  if speed < 4 then
    -- Hardly any speed left: stand upright and sink.
    ship.hold("up")
    speed = -flight.vertical_speed
  else
    ship.hold("surface_retrograde")
  end
  local hover = body.gravity / craft.max_acceleration
  local too_fast = speed - safe_speed()
  if too_fast < -1 then
    ship.throttle(0)
  else
    ship.throttle(math.max(0, math.min(1, 0.8 + 2 * too_fast / craft.max_acceleration, 1)))
    if flight.height < 3 then ship.throttle(math.max(0, math.min(1, hover + 2 * too_fast / craft.max_acceleration))) end
  end
  if craft.stage_spent then ship.stage() end
  wait(0.1)
end
ship.throttle(0)
ship.hold("attitude")
print(string.format("Down on %s, with %.0f m/s of fuel left", body.name, craft.delta_v))
