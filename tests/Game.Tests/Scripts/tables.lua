local t = {1, 2, 3, nil, 5}
print(#t, t[1], t[5], t[6], #{}, #{1}, #{nil}, #{nil, 2}, #{n = 1}, #{1, 2, [4] = 4})
t = {} for i = 1, 10 do t[i] = i * i end print(#t, t[10]) t[#t] = nil print(#t) t[#t + 1] = "x" print(#t, t[10])
t = {10, 20, 30} table.insert(t, 40) table.insert(t, 1, 5) table.insert(t, 3, 15) print(table.concat(t, " ")) print(table.remove(t), table.remove(t, 1), table.remove(t, 2), table.concat(t, " "))
print(table.remove({}), #t, table.remove(t, #t + 1), table.remove({}, 0), pcall(table.remove, t, 7) == false, pcall(table.insert, t, 9, 1) == false, pcall(table.insert, t, 0, 1) == false, pcall(table.insert, t) == false, pcall(table.insert, t, 1, 2, 3) == false)
print(table.unpack({1, 2, 3})) print(table.unpack({1, 2, 3}, 2)) print(table.unpack({1, 2, 3}, 2, 5)) print((table.unpack({1, 2, 3}))) print(select("#", table.unpack({}, 1, 3)))
local p = table.pack(1, nil, 3, nil) print(p.n, p[1], p[2], p[3], p[4], #table.pack())
print(table.concat(table.move({1, 2, 3}, 1, 3, 2), ","), table.concat(table.move({1, 2, 3}, 2, 3, 1), ","), table.concat(table.move({1, 2, 3}, 1, 3, 1, {}), ","), #table.move({1, 2, 3}, 1, 0, 5))
-- keys
t = {} t[1] = "a" t[1.0] = "b" t["1"] = "c" t[2^53] = "d" print(t[1], t["1"], t[2^53 | 0], #t) t[1.5] = "e" print(t[1.5], t[3 / 2])
t = {[true] = 1, [false] = 2} print(t[true], t[false], t[nil], pcall(function() t[nil] = 1 end) == false, pcall(function() t[0/0] = 1 end) == false, t[0/0])
local k = {} t[k] = "table key" print(t[k], t[{}]) t[print] = 1 print(t[print])
t = {x = 1, y = 2, ["a b"] = 3, [10 + 5] = 4; "positional", z = {w = 5}} print(t.x, t["y"], t["a b"], t[15], t[1], t.z.w, t.nope)
-- pairs, next: the order is ours alone, so these only add up
local function count(t) local n, s = 0, 0 for k, v in pairs(t) do n = n + 1 s = s + v end return n, s end
t = {1, 2, 3, a = 4, b = 5} print(count(t)) t.a = nil t[2] = nil print(count(t)) t.c = 6 t[2] = 7 print(count(t))
for k in pairs(t) do t[k] = nil end print(next(t), count(t)) print(next({}), next({5}), next({a = 1}), pcall(next, {}, "nope") == false)
t = {} for i = 1, 100 do t["k" .. i] = i end for i = 1, 100, 2 do t["k" .. i] = nil end print(count(t)) for i = 1, 100 do t["n" .. i] = 1 end print(count(t))
t = {} for i = 10, 1, -1 do t[i] = i end print(#t, count(t)) t = {} for i = 2, 5 do t[i] = i end t[1] = 1 print(#t) t[7] = 7 print(#t == 5 or #t == 7) t[6] = 6 print(#t)
for i, v in ipairs({1, 2, nil, 4}) do print(i, v) end for i, v in ipairs({}) do print("never") end
for k, v in next, {5} do print(k, v) end
t = {} for i = 1, 5 do t[#t + 1] = i end for i, v in ipairs(t) do if v == 2 then table.remove(t, i) end end print(table.concat(t, ","))
-- sort
local function sorted(t, f) table.sort(t, f) return table.concat(t, " ") end
print(sorted({3, 1, 2}), sorted({"b", "a", "C"}), sorted({3, 1, 2}, function(a, b) return a > b end), sorted({}), sorted({1}), sorted({2.5, 1, 2}), sorted({5, 5, 5, 1, 1}))
print(pcall(table.sort, {1, "a", 2}) == false, pcall(table.sort, {1, 2, {}}) == false, pcall(table.sort, {3, 2, 1}, 5) == false)
t = {} for i = 1, 500 do t[i] = (i * 7919) % 503 end table.sort(t) for i = 2, #t do assert(t[i - 1] <= t[i]) end table.sort(t, function(a, b) return a > b end) for i = 2, #t do assert(t[i - 1] >= t[i]) end print(t[1], t[500])
t = {{n = "b", v = 2}, {n = "a", v = 1}, {n = "c", v = 3}} table.sort(t, function(x, y) return x.v < y.v end) print(t[1].n, t[2].n, t[3].n)
-- several at once
local a, b, c = (function() return 1, 2, 3 end)() print(a, b, c) a, b = b, a print(a, b) local d, e = (function() return 1, 2 end)(), 10 print(d, e)
t = {1, 2, 3} local i = 1 i, t[i] = i + 1, 20 print(i, t[1], t[2]) t = {f = {}} t.f.x, t.f.y = 1, 2 print(t.f.x, t.f.y) a, b, c = 1 print(a, b, c) a, b = 1, 2, 3 print(a, b)
t = {(function() return 1, 2, 3 end)()} print(#t) t = {(function() return 1, 2, 3 end)(), 10} print(#t) t = {((function() return 1, 2, 3 end)())} print(#t)
t = {} for i = 1, 200 do t[i] = i end print(#t, select("#", table.unpack(t)), (select(200, table.unpack(t))))
local big = {1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31,32,33,34,35,36,37,38,39,40,41,42,43,44,45,46,47,48,49,50,51,52,53,54,55,56,57,58,59,60,61,62,63,64,65,66,67,68,69,70,71,72,73,74,75,76,77,78,79,80,81,82,83,84,85,86,87,88,89,90,91,92,93,94,95,96,97,98,99,100,101,102,103,104,105, table.unpack({106, 107})}
print(#big, big[50], big[51], big[100], big[101], big[107]) print(rawlen({1, 2}), rawlen("abc"), rawequal(t, t), rawequal({}, {}), rawequal(1, 1.0), rawget(t, 5), rawset(t, 5, "z") == t, t[5])
