-- Carries out the next burn that is planned on the map.
if not burn.delta_v then
  print("There is no burn planned. Draw one on the map first.")
  return
end
print(string.format("%.0f m/s, in %.0f s", burn.delta_v, burn.time_to_ignition))

-- Turn first, and let the time go by. The last minute runs at its own speed.
if craft.stage_spent then ship.stage() end
ship.hold("burn")
wait(5)
if burn.time_to_ignition > 120 then
  ship.warp_to(flight.clock + burn.time_to_ignition - 60)
end
wait(burn.time_to_ignition)

-- Burn, and more gently in the last second.
while burn.delta_v do
  ship.throttle(math.max(0.05, burn.delta_v / craft.max_acceleration))
  if craft.stage_spent then ship.stage() end
  wait(0.1)
end
ship.throttle(0)
print("Done")
