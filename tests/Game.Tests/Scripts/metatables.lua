local V = {} V.__index = V
local function vec(x, y) return setmetatable({x = x, y = y}, V) end
V.__add = function(a, b) return vec(a.x + b.x, a.y + b.y) end V.__sub = function(a, b) return vec(a.x - b.x, a.y - b.y) end
V.__mul = function(a, b) if type(a) == "number" then return vec(a * b.x, a * b.y) elseif type(b) == "number" then return vec(a.x * b, a.y * b) end return a.x * b.x + a.y * b.y end
V.__unm = function(a) return vec(-a.x, -a.y) end V.__eq = function(a, b) return a.x == b.x and a.y == b.y end V.__tostring = function(a) return "(" .. a.x .. ", " .. a.y .. ")" end
V.__len = function() return 2 end V.__lt = function(a, b) return a.x < b.x end V.__le = function(a, b) return a.x <= b.x end V.__call = function(self, k, ...) return self[k], ... end
V.__concat = function(a, b) return tostring(a) .. "~" .. tostring(b) end function V:length2() return self * self end
local a, b = vec(1, 2), vec(3, 4)
print(tostring(a + b), tostring(a - b), a * b, tostring(a * 2), tostring(2 * a), tostring(-a), #a, a == b, a == vec(1, 2), a ~= vec(1, 2), a < b, a > b, a <= b, a >= b, a("x", 9), a:length2())
print(a .. b, a .. "s", "s" .. a, 1 .. a, "p" .. "q" .. a, a .. "p" .. "q", "p" .. a .. "q" .. "r") print(string.format("%s and %5s|", a, "x"), rawequal(a, vec(1, 2)), getmetatable(a) == V)
if a < b and not (a > b) and a ~= b then print("compared") end print(a < b == true, not (a == b)) local r = a == b and 1 or 2 print(r)
-- the other operators
local log = {} local M = {} for _, n in ipairs({"add", "sub", "mul", "div", "mod", "pow", "unm", "idiv", "band", "bor", "bxor", "shl", "shr", "bnot"}) do M["__" .. n] = function(x, y) return n .. (type(x) == "table" and "L" or "") .. (type(y) == "table" and "R" or "") end end
local o = setmetatable({}, M) print(o + 1, 1 - o, o * o, o / 2, 2 % o, o ^ 2, -o, o // 1, o & 1, 1 | o, o ~ 1, o << 1, 1 >> o, ~o, "a" + o, 1.5 & o)
-- __index and __newindex: functions, tables, chains
local base = {hello = "from base"} local mid = setmetatable({mid = 1}, {__index = base}) local top = setmetatable({}, {__index = mid}) print(top.hello, top.mid, top.none, rawget(top, "mid"))
local seen = {} local proxy = setmetatable({}, {__index = function(t, k) return k .. "?" end, __newindex = function(t, k, v) rawset(t, k, v * 2) end}) print(proxy.abc, proxy[5]) proxy.x = 10 print(proxy.x) proxy.x = 11 print(proxy.x)
local store = {} local p2 = setmetatable({}, {__newindex = store}) p2.k = 1 print(rawget(p2, "k"), store.k) local d = setmetatable({}, {__index = function() return 7 end}) d.n = d.n + 1 print(d.n)
local ro = setmetatable({}, {__newindex = function() error("read only", 0) end}) print(pcall(function() ro.x = 1 end)) print(pcall(rawset, ro, "x", 1), ro.x)
-- calls
local adder = setmetatable({}, {__call = function(self, a, b) return a + b end}) print(adder(1, 2), pcall(adder, 3, 4)) print(select("#", setmetatable({}, {__call = function(...) return ... end})(1, 2)))
local nested = setmetatable({}, {__call = adder}) print(pcall(nested, 1) == false)
-- comparing: only the result counts, as true or false
local odd = setmetatable({}, {__lt = function() return nil end, __le = function() return "yes" end, __eq = function() return 1 end}) print(odd < odd, odd <= odd, odd == setmetatable({}, getmetatable(odd)), odd == odd, odd == 1, pcall(function() return odd < 1 end), pcall(function() return {} < {} end) == false)
-- __metatable, __name, __pairs
local locked = setmetatable({}, {__metatable = "locked"}) print(getmetatable(locked), pcall(setmetatable, locked, {}) == false) print(getmetatable("").__index == string, getmetatable({}), ("x").len == string.len)
for k, v in pairs(setmetatable({}, {__pairs = function(t) return function(_, k) if not k then return 1, 2 end end, t, nil end})) do print(k, v) end
print(setmetatable({}, nil) ~= nil, pcall(setmetatable, 1, {}) == false, pcall(setmetatable, {}) == false) for i, v in ipairs(setmetatable({1, 2}, {__index = function(t, i) if i <= 4 then return i * 10 end end})) do print(i, v) end
print(#setmetatable({1, 2, 3}, {__len = function() return 10 end}), rawlen(setmetatable({1, 2, 3}, {__len = function() return 10 end})), table.concat(setmetatable({}, {__index = function(_, i) return "i" .. i end, __len = function() return 3 end}), ","), table.unpack(setmetatable({}, {__index = function(_, i) return i * i end}), 1, 3))
local lt = setmetatable({}, {__len = function() return 2 end, __index = function(_, k) return k end}) table.insert(lt, "new") print(rawget(lt, 3)) local st = setmetatable({}, {__index = function(_, k) return nil end}) st[1] = 3 st[2] = 1 table.sort(st) print(st[1], st[2])
-- inheritance
local Animal = {} Animal.__index = Animal function Animal.new(name) return setmetatable({name = name}, Animal) end function Animal:speak() return self.name .. " makes a sound" end
local Dog = setmetatable({}, {__index = Animal}) Dog.__index = Dog function Dog.new(name) local d = Animal.new(name) return setmetatable(d, Dog) end function Dog:speak() return Animal.speak(self) .. ": woof" end print(Animal.new("cat"):speak(), Dog.new("rex"):speak())
_G.newglobal = 5 print(newglobal, _G == _G._G, _G.print == print) setmetatable(_G, {__index = function(_, k) return "global " .. k end, __newindex = function(t, k, v) rawset(t, k, "set " .. v) end}) print(undefined) fresh = "v" print(fresh) setmetatable(_G, nil) print(undefined)
print(tostring(setmetatable({}, {__tostring = function() return "T" end})), pcall(tostring, setmetatable({}, {__tostring = function() return {} end})) == false) local e = setmetatable({}, {__eq = function() error("no") end}) print(e == e, pcall(function() return e == {} end), e ~= 1)
