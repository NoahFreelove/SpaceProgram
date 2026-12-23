-- From a low orbit down to the ground, on a world without air. It does not look for
-- flat ground: start it where you want to come down about a quarter of the way round.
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

-- 2. How fast may we be at this height, and still stop in time? 50 metres up we want to be
-- slow, and sink from there. Counting on 80 % of the engine leaves something for surprises.
local function safe_speed()
  local sinking = 1.5 + math.min(flight.height, 50) / 10
  local braking = math.max(0.3, 0.8 * craft.max_acceleration - body.gravity)
  return sinking + math.sqrt(2 * braking * math.max(0, flight.height - 50))
end

-- 3. Fall, and push against the way we are going whenever that is too fast.
while not flight.landed do
  if flight.horizontal_speed > 0.5 then ship.hold("surface_retrograde") else ship.hold("up") end
  if engine_ready() then
    local hover = craft.weight / craft.max_thrust -- the throttle that carries us
    local too_fast = flight.surface_speed - safe_speed()
    ship.throttle(hover + 2 * too_fast / craft.max_acceleration)
  end
  wait(0.1)
end
ship.throttle(0)
ship.hold("attitude")
print(string.format("Down on %s, with %.0f m/s left in the tanks", body.name, craft.delta_v))
