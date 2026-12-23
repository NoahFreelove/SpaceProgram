-- Whole numbers and others, and how they mix.
print(1, 1.0, -0.0, 1e15, 1e14, 123456789012345678, 0.1, 1/3, 100 // 1e300)
print(7 // 2, -7 // 2, 7 // -2, -7 // -2, 7.5 // 2, -7.5 // 2, 7 // 0.5)
print(7 % 3, -7 % 3, 7 % -3, -7 % -3, 7.5 % 2, -7.5 % 2, 7.5 % -2, 5 % math.huge, -5 % math.huge, 5 % -math.huge)
print(6 / 2, 7 / 2, 2 ^ 10, 2 ^ 0.5, 2 ^ -1, (-8) ^ (1 / 3) ~= (-8) ^ (1 / 3), -2 ^ 2)
print(math.maxinteger + 1 == math.mininteger, math.mininteger - 1 == math.maxinteger, math.mininteger // -1, math.mininteger % -1)
print(math.maxinteger * 2, math.maxinteger + 0.0, math.maxinteger // 1 | 0)
print(9223372036854775807, 9223372036854775808, -9223372036854775808, 0xffffffffffffffff, 0x7fffffffffffffff + 1)
print(1 == 1.0, 2^53 == 2^53 + 1, math.maxinteger == math.maxinteger + 0.0, math.maxinteger < math.maxinteger + 0.0, math.mininteger <= math.mininteger + 0.0)
print(1 < 1.5, 2 > 1.5, -1 < -0.5, 1 <= 1.0, 3 >= 3.5, 0/0 == 0/0, 0/0 < 1, 0/0 > 1, 1 < 0/0)
print(3 & 5, 3 | 5, 3 ~ 5, ~0, ~5, 1 << 62, 1 << 63, 1 << 64, -1 >> 1, -1 >> 63, 1 << -1, 2 >> -1, 5.0 & 3)
print("10" + 5, "0x10" + 0, "1e1" * 1, " 7 " + 0, 10 .. 20, 1.5 .. "", -0.0 .. "", 2^63 .. "")
print(0x.8p1, 0xA.8, 0x1p-2, 0xAp4, 3e2, .5, 5., 3.e1)
print(math.type(1), math.type(1.0), math.type("1"), math.type(2^31), math.type(1 // 1.0), math.type(3 / 1), math.type(10 // 2))
print(math.tointeger(3.0), math.tointeger(3.5), math.tointeger("8"), math.tointeger({}), math.tointeger(2^63))
print(tonumber("  0x1F  "), tonumber("1e"), tonumber("1 2"), tonumber(""), tonumber(" "), tonumber("0x"), tonumber("1."), tonumber(".5"), tonumber("."), tonumber("-0x10"), tonumber("- 1"), tonumber("1e+5"), tonumber("inf"), tonumber("nan"))
print(tonumber("ff", 16), tonumber("zz", 36), tonumber("8", 8), tonumber("-101", 2), tonumber("7fffffffffffffff", 16), tonumber("ffffffffffffffff", 16), tonumber(" 11 ", 2), tonumber("1.5", 10))
print(tonumber("9223372036854775807"), tonumber("9223372036854775808"), tonumber("-9223372036854775808"), tonumber("-9223372036854775809"))
print(math.floor(3.7), math.floor(-3.7), math.ceil(3.2), math.ceil(-3.2), math.floor(1e100), math.floor(5), math.ceil(-0.5))
print(math.abs(-5), math.abs(-5.5), math.abs(math.mininteger), math.max(1, 2.5, 2), math.min(3, 1, 2), math.max(1, 1.0), math.max(2.0, 2))
print(math.fmod(7, 3), math.fmod(-7, 3), math.fmod(7, -3), math.fmod(7.5, 2), math.fmod(-7.5, 2), math.fmod(math.mininteger, -1))
print(math.modf(3.7), math.modf(-3.7), math.modf(5), math.modf(math.huge), math.modf(-math.huge))
print(math.sqrt(16), math.sqrt(2), math.pi, math.huge, -math.huge, math.ult(1, -1), math.ult(-1, 1))
print(math.exp(0), math.log(8, 2), math.log(1000, 10), math.log(0), math.log(27, 3) > 2.99, math.sin(0), math.cos(0), math.atan(1) * 4, math.atan(1, -1), math.atan(-0.0, -1))
print(8 // 3 * 3 + 8 % 3, 2 ^ 3 ^ 2, 1 .. 2 == "12", not nil == true, not 1 == 2, 1 + 2 < 4 and 5 or 6, #"abc" + 1, -3 ^ 2, 2 * 3 % 4)
print(1 | 2 ~ 3 & 4 << 1, 5 & 6 == 4, "a" .. 1 + 2, 1 < 2 == true, -"2" + 0, - - 2)
for i = 1, 3 do seen = i end print(seen)
for i = 3, 1 do print("never") end
for i = 3, 1, -1 do print(i) end
for i = 1.0, 2 do print(i) end
for i = 1, 2, 0.5 do print(i) end
for i = 1, 0.5 do print("never") end
for i = math.maxinteger - 1, math.maxinteger do print(i) end
for i = math.mininteger, math.mininteger + 2, 2 do print(i) end
for i = 1, math.huge do if i > 3 then break end print(i) end
for i = -1, -math.huge, -1 do if i < -3 then break end print(i) end
for i = 1, 3 do local j = i i = 10 print(j, i) end
print((pcall(function() for i = 1, 10, 0 do end end)))
print(5 // 0.0, -5 // 0.0, 0/0 ~= 0/0, 5 % math.huge, (pcall(function() return 5 // 0 end)))
print(1e308 * 10, -1e308 * 10, 5e-324, 5e-324 / 2, 2^1023 * 2, 1.7976931348623157e308)
print(100000000000000, 1e100, 12345.678, 1e-5, 123456.789e3, 0.1 + 0.2, 1e15 + 0.5, 3.14159265358979)
