-- Carries out the next burn that is planned on the map.
if not burn.delta_v then
  print("There is no burn planned. Draw one on the map first.")
  return
end
print(string.format("%.0f m/s, in %.0f s", burn.delta_v, burn.time_to_ignition))

-- An empty stage goes, and the next one is lit. Until it pushes there is nothing to steer with.
local function engine_ready()
  if craft.stage_spent then ship.stage() return false end
  if craft.max_thrust == 0 then error("there is no engine left that pushes", 0) end
  return true
end

-- Turn first, and let the time go by. The last minute runs at its own speed.
wait_until(engine_ready)
ship.hold("burn")
wait(5)
if burn.time_to_ignition > 120 then
  ship.warp_to(flight.clock + burn.time_to_ignition - 60)
end
wait(burn.time_to_ignition)

-- Burn, and more gently in the last second.
while burn.delta_v do
  if engine_ready() then ship.throttle(math.max(0.05, burn.delta_v / craft.max_acceleration)) end
  wait(0.1)
end
ship.throttle(0)
print("Done")
