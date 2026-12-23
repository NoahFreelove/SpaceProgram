-- A story is a script that mostly waits. It is written in the order in which it happens, and it
-- goes on from where it was after loading, and on the next flight of the career.

-- Says something, and gives them time to say it.
local function line(who, text) wait(say(who, text) or 5) end
-- Whoever flies. Outside of a career nobody has a name.
local function pilot() return career.pilot or "Pilot" end

-- Somebody is aboard, going round, with the sun behind the world.
local function in_the_dark()
  return flight.situation == "orbiting" and flight.sunlight == 0
    and (career.pilot or not career.here and craft.seats > 0)
end
local function wait_for_dark()
  while not in_the_dark() do wait(5) end
end

-- ------------------------------------------------------------------ the first night

wait_for_dark()
wait(60) -- metal takes a while to cool down
if not career.flag("knocking.heard") then
  line(pilot(), "Did one of you just knock?")
  line("okafor", string.format("We are %.0f kilometres below you. Nobody here can reach.", flight.altitude / 1000))
  line(pilot(), "Three times. On the outside.")
  career.note("heard", true) -- the mission in missions/knocking.json waits for this
  line("okafor", "Then please do not open the door.")
end

-- The mission notes that somebody has been asked to listen. Without a career there is nobody to ask.
while career.here and career.flag("knocking.asked") ~= "true" do wait(5) end

-- ------------------------------------------------------------------ listening

local function quiet() -- the engine is off, the lamps are out, and time is not in a hurry
  return not craft.lights and craft.throttle == 0 and flight.warp == 1
end

while not (in_the_dark() and craft.has_lights) do wait(5) end
line("okafor", "You are on the dark side. Lamps out, engine off, one second per second. Then listen.")
while not (in_the_dark() and quiet()) do wait(1) end
wait(20)
line(pilot(), "There. Knock, knock, knock.")
line("varga", "That is the tank! It gets cold, it gets smaller, it makes a noise.")
say("okafor", "Thank you, Tomasz. Knock back, please. Three times, with the lamps.") -- and listen at once

-- Counts how often the lamps go on, until they have been left alone for six seconds.
local function count_knocks()
  local count = 0
  while not craft.lights do wait(0.1) end
  repeat
    if craft.lights then count = count + 1 end
    local before = craft.lights
    local changed = wait_until(function() return craft.lights ~= before end, 6)
  until not changed
  return count
end

local words = { "one", "two", "three", "four", "five" }
local knocks = count_knocks()
while knocks ~= 3 do
  say("okafor", "That was " .. (words[knocks] or "a great many") .. ". Three, please. We do not want to confuse it.")
  knocks = count_knocks()
end

line(pilot(), "It has stopped.")
wait(10)
line(pilot(), "Four.")
line("okafor", "Say again?")
line(pilot(), "It knocked four times.")
career.note("answered", true) -- this is what the mission pays for
line("varga", "Tanks do not count.")
line("okafor", "This one does. Come home, and leave the lamps on.")
