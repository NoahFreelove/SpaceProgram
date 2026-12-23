-- From a low orbit home through thick air: heat shield first, then parachutes, then the
-- ground. Everything but the capsule is left behind on the way. Start it about a third of
-- the way round before the place where you want to come down.
if flight.landed then
  print("We are on the ground already.")
  return
end
if body.air_density < 0.3 then
  print("Parachutes alone stop nobody on " .. body.name .. ". Take the landing with engines.")
  return
end
if craft.parachutes == 0 then
  print("There is no parachute on board.")
  return
end

-- 1. Slow down until the orbit dips into the air, deep enough to stay there. Much deeper
-- would be a hard and hot way down.
local deep = 0.4 * body.air_height
if orbit.periapsis and orbit.periapsis > deep then
  ship.hold("retrograde")
  wait(20)
  while orbit.periapsis and orbit.periapsis > deep do
    if craft.stage_spent then
      ship.stage()
    elseif craft.max_thrust == 0 then
      error("there is no engine left that pushes", 0)
    else
      ship.throttle(1)
    end
    wait(0.1)
  end
  ship.throttle(0)
end
print("On the way down")

-- 2. Off with everything, down to the stage that has the parachutes.
while craft.next_stage ~= "parachutes" and craft.next_stage ~= "none" do
  ship.stage()
  wait(2)
end

-- 3. Backwards into the fire: that is where the heat shield is.
ship.hold("surface_retrograde")

-- 4. The parachutes, as soon as the cloth can stand it and the ground is not far. If it is
-- near and we are still too fast, a torn parachute is better than none.
wait_until(function()
  local near = math.max(5000, -20 * flight.vertical_speed)
  return flight.landed or flight.height < near and craft.parachute_state == "safe"
    or flight.height < near / 4 and flight.vertical_speed < 0
end)
ship.parachutes()
print(string.format("Parachutes out at %.0f m and %.0f m/s", flight.height, flight.surface_speed))
ship.hold("up")

-- 5. Legs, if there are any. On water it is over as soon as we swim. An engine that is still there makes the last metres softer.
wait_until(function() return flight.height < 300 or flight.landed end)
ship.gear(true)
while not flight.landed do
  if craft.max_thrust > 0 then
    local too_fast = -flight.vertical_speed - 1.5 - flight.height / 10
    ship.throttle(craft.weight / craft.max_thrust + 2 * too_fast / craft.max_acceleration)
  end
  wait(0.1)
end
ship.throttle(0)
ship.hold("attitude")
print((flight.situation == "splashed" and "Afloat on " or "Down on ") .. body.name)
