print("a\tb\\n\"q\" \65\066 \x41\u{48}\u{20AC} \z
       joined", 'single "double"', [[long
text]], [==[with ]] inside]==])
print(#"", #"abc", #"\0\0", #"\u{10FFFF}", ("x"):len())
print(("hello"):sub(2, 3), ("hello"):sub(-3), ("hello"):sub(2), ("hello"):sub(0), ("hello"):sub(10), ("hello"):sub(-100, 2), ("hello"):sub(3, 2), ("hello"):sub(math.mininteger, math.maxinteger))
print(("Hello"):upper(), ("Hello"):lower(), ("Hello"):reverse(), ("ab"):rep(3), ("ab"):rep(3, ","), ("ab"):rep(0), ("ab"):rep(-1), (""):rep(1000000000), ("x"):rep(1, "sep"))
print(("ABC"):byte(), ("ABC"):byte(2), ("ABC"):byte(1, -1), ("ABC"):byte(10), ("ABC"):byte(-1), string.char(72, 105), string.char(), #string.char(0, 255))
print("a" < "b", "a" < "B", "abc" < "abd", "ab" < "abc", "" < "a", "a" <= "a", "Z" < "a", "a\0b" < "a\0c", "10" < "9")
print(tostring(nil), tostring(true), tostring(12), tostring(1.5), tostring("x"), type(tostring(print)))
-- find and match
print(("hello world"):find("wor"), ("hello world"):find("l"), ("hello world"):find("l", 5), ("hello world"):find("xyz"), ("hello world"):find(""), ("hello world"):find("", 20), ("hello world"):find("", 12))
print(("a.b"):find("."), ("a.b"):find(".", 1, true), ("a.b"):find("%."), ("a+b"):find("+", 1, true), ("abc"):find("b", -1), ("abc"):find("b", -2))
print(("key = value"):match("(%w+)%s*=%s*(%w+)"), ("key = value"):match("%w+"), ("  trim  "):match("^%s*(.-)%s*$") .. "|", ("2024-05-06"):match("(%d+)-(%d+)-(%d+)"))
print(("hello"):match("()ll()"), ("hello"):match("(h)(e)(l+)"), ("abc"):match("^b"), ("abc"):match("b", 2), ("abc"):match("^b", 2), ("abc"):match("c$"), ("a$c"):match("a$c"))
print(("f(a(b)c)d"):match("%b()"), ("THE (quick) fox"):find("%((%a+)%)"), ("x = [[y]]"):match("%[%[(.-)%]%]"), ("aaa"):match("a-"), ("aaab"):match("a-b"), ("aaa"):match("a?a?a?a?"))
print(("THE (quick) fox"):gsub("%f[%a]%a+", string.lower), ("hello hello"):match("(%w+) %1"), ("abcabd"):match("(ab)c%1"), ("[]"):match("[]]"), ("a-z"):match("[a%-z]+"), ("^"):match("[%^]"), ("b"):match("[^a]"))
print(("%d"):gsub("%%d", "x"), ("abc"):gsub("", "-"), ("abc"):gsub(".", {a = 1, b = false, c = "see"}), ("abc"):gsub("%w", "%0%0"), ("abc def"):gsub("(%w+) (%w+)", "%2 %1"), ("aaa"):gsub("a", "b", 2), ("abc"):gsub("b", "%%"))
print(("abc"):gsub("%w", function(c) if c == "b" then return "[" .. c .. "]" end end), ("a b c"):gsub(" ", "", 0), ("hello"):gsub("l*", "x"), ("abc"):gsub("^a", "x"), ("aaa"):gsub("^a", "x"), ("ab"):gsub("()", "%1"))
for k, v in ("a=1, b=2, c=3"):gmatch("(%w+)=(%w+)") do seen = (seen or "") .. k .. v end print(seen)
for w in ("one two  three"):gmatch("%a+") do print(w) end
for p in ("abc"):gmatch("()") do print(p) end
for a in ("aXbX"):gmatch("(.-)X") do print(a) end
print(("x"):rep(10):gsub("x", "%0", 3), ("äöü"):len(), ("äöü"):upper(), ("one;two;;four"):find(";", 5), ("a,b,,c"):gsub(",", ";"))
print(("0123456789"):match("[3-6]+"), ("foo.bar_baz"):match("[%w_]+$"), ("  x"):find("%S"), ("a\nb"):match("a.b"), ("\0a"):match("%z") == nil, ("tab\t"):find("%c"), ("A1!"):match("%p"), ("xyz"):match("[x-]+"), ("-"):match("[a-]"))
-- format
print(string.format("%d %5d %-5d| %05d %+d % d %.3d", 1, 2, 3, 4, 5, 6, 7), string.format("%x %X %#x %o %#o", 255, 255, 255, 8, 8), string.format("%c%c", 72, 105))
print(string.format("%f %.2f %10.3f %-10.1f| %+.1f %05.1f", 1.5, 2.345, 3.14159, 2.5, 3.0, 4.5), string.format("%e %.2e %E %.0e", 12345.678, 0.00012, 1e100, 5.5))
print(string.format("%g %g %g %g %g %g %.3g %#.3g %g", 1e20, 0.1, 100, 1e-5, 123456789, 0.0001, 3.14159, 1, 1e15), string.format("%.0f %.0f %.0f %.0f", 0.5, 1.5, 2.5, 3.5))
print(string.format("%s %10s %-10s| %.2s %s %s %s", "a", "b", "c", "defg", nil, true, 1.5), string.format("%q %q %q", "a\nb\0c\"\\", 1, true), string.format("%%"), string.format("%5s%%", 50))
print(string.format("%d", 3.0), string.format("%d", "10"), string.format("%s", 10 // 1), string.format("%.14g", 0.1), string.format("%.17g", 0.1), string.format("%.20f", 0.1), string.format("%5.1f|%-8.3s|", -0.04, "abcdef"))
print(string.format("%.3f %.1f %g %f", 1/0, -1/0, 1/0, 2^70), string.format("%i", 42), string.format("%-5c|%5c|", 65, 66), string.format("%.10d", -5), string.format("%x", -1), string.format("%08.3f", -3.14159))
print(string.format("%99.1f", 1), #string.format("%.99f", 1/3), string.format("% 5d|%+5d|%-+5d|", 42, 42, 42))
print(pcall(string.format, "%d", 1.5) == false, pcall(string.format, "%d") == false, pcall(string.format, "%y", 1) == false, pcall(string.format, "%100d", 1) == false, pcall(string.rep, "x", 1 << 40) == false)
-- utf8
print(utf8.char(72, 228, 8364, 128640), #utf8.char(128640), utf8.len("häß€"), utf8.len("\xff"), utf8.codepoint("h€", 1, -1), utf8.offset("a€b", 3), utf8.offset("a€b", -1), utf8.offset("a€b", 0, 3), utf8.len("abc", 2), utf8.len(""), utf8.offset("abc", 5))
for p, c in utf8.codes("aé€") do print(p, c) end
for c in ("aé€"):gmatch(utf8.charpattern) do print(c, #c) end
print(#("\u{7FF}\u{800}\u{FFFF}\u{10000}"), "\u{0}" == "\0", utf8.len("\u{D7FF}"), utf8.len("\xed\xa0\x80"), utf8.len("\xc0\x80"))
print(#table.concat({}), table.concat({1, 2, 3}), table.concat({1, 2, 3}, ", "), table.concat({1, 2, 3}, ", ", 2), table.concat({1, 2, 3}, ", ", 2, 3), table.concat({"a", 1.5, 2}, "-"), table.concat({1, 2, 3}, ",", 3, 2))
