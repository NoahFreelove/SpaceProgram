-- closures share variables, and each round of a loop has its own
local fs = {} for i = 1, 3 do local j = i * 10 fs[i] = function() j = j + 1 return i, j end end print(fs[1](), fs[1](), fs[2](), fs[3]())
local function counter() local n = 0 return function() n = n + 1 return n end, function() return n end end
local up, get = counter() up() up() print(get()) local up2, get2 = counter() up2() print(get(), get2())
local w = 0 local ws = {} while w < 3 do w = w + 1 local x = w ws[w] = function() x = x + 1 return x end end print(ws[1](), ws[1](), ws[2](), ws[3]())
local r = 0 repeat local done = r >= 2 local f = function() return done end r = r + 1 until f() print(r)
for k, v in pairs({a = 1}) do fs[k] = function() v = v + 1 return k, v end end print(fs.a()) print(fs.a())
do local a = 1 local function f() return a end a = 2 print(f()) end
local function outer(a) return function(b) return function(c) a = a + 1 return a + b + c end end end local g = outer(1)(10) print(g(100), g(100))
-- recursion, several results, any number of arguments
local function fact(n) if n <= 1 then return 1 end return n * fact(n - 1) end print(fact(20), fact(21))
local function va(...) local a, b = ... return select("#", ...), a, b, ... end print(va()) print(va(1)) print(va(1, 2, 3)) print((va(1, 2, 3))) print(va(nil, nil))
local function pass(...) return ... end print(pass(1, 2), pass(3, 4)) print((pass(1, 2))) print(#{pass(1, 2, 3)}, #{pass(1, 2, 3), 4}, select(-1, 1, 2, 3), select(2, "a", "b", "c")) print(pcall(select, 0) == false)
local function tail(n) if n == 0 then return "deep" end return tail(n - 1) end print(tail(100000))
local function sum(...) local s = 0 for _, v in ipairs({...}) do s = s + v end return s end print(sum(1, 2, 3), sum()) print(pcall(function(...) return select("#", ...) end, nil, nil))
local function many() return 1, 2, 3 end local t = {many(), many()} print(#t) print(many(), 1) print((many())) local x, y, z, u = many() print(x, y, z, u) if many() then print("yes") end
local obj = {n = 5} function obj:get(k) return self.n + (k or 0) end function obj.make(n) return {n = n, get = obj.get} end print(obj:get(), obj.get(obj, 1), obj.make(7):get(2), obj.get({n = 1}))
local a = {b = {c = {}}} function a.b.c.f(x) return x * 2 end function a.b.c:g(x) return self == a.b.c, x end print(a.b.c.f(4), a.b.c:g(5))
print((function(a, b) return b, a end)(1, 2), type(function() end), (function(...) local a, b, c = ... return c end)(1, 2))
local s = "x" print(s:rep(3), ("%d"):format(5), #s:rep(10), s:upper():lower()) print(type(print) == "function", print == print)
-- goto, break, nested loops
for i = 1, 3 do for j = 1, 3 do if j == 2 then goto continue end if i == 3 then break end print(i, j) ::continue:: end end
do local i = 1 ::top:: if i <= 3 then i = i + 1 goto top end print(i) end
do local fs = {} local i = 1 ::again:: local x = i fs[i] = function() x = x + 1 return x end i = i + 1 if i <= 3 then goto again end print(fs[1](), fs[1](), fs[2](), fs[3]()) end
while true do if true then break end end repeat local z = 1 until z == 1 for _ = 1, 0 do end
do goto done local q ::done:: end print("reached")
-- and, or, not
print(nil and 1, false or nil, 1 and 2, nil or 3, false == nil, not 0, 1 and nil or 4, false and error("never"), true or error("never")) print(1 == 1 and "same" or "other", 1 < 2 and 3 > 4, not (1 > 2) and 7, (nil or false) == false)
local n = 0 local function tick(v) n = n + 1 return v end local _ = tick(false) and tick(true) or tick(3) print(n, _) local x = nil x = x or 5 x = x and x + 1 print(x)
local v = 5 v = v > 3 and v or 0 print(v) v = {v} print(v[1]) local m = 1 m = m == 1 print(m) local c1, c2 = 1 < 2, "a" == "b" print(c1, c2, c1 ~= c2)
-- shadows and constants
local x = 1 do local x = x + 1 print(x) do local x = x + 1 print(x) end end print(x) local K <const> = 42 print(K) local function x() return "f" end print(x())
local function f(a, a2) a = a or "d" local a = a .. "!" return a, a2 end print(f()) print(f("x", 1, 2, 3))
print(#"abc" == 3, -2 ^ 2, 2 ^ -1, "a" .. "b" == "ab", 1 .. "", not not nil) print(((1)), (("a"))) ; ; ; local t2 = {f = function() return {g = function() return "chain" end} end} print(t2.f().g(), t2["f"]()["g"]())
