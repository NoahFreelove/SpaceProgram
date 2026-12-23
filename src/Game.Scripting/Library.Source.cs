namespace Game.Scripting;

internal static partial class Library
{
    /// <summary>A function with a dot in its name is for scripts, and so is <c>require</c>. The others take over from the function in C# of the same name when a
    /// metamethod is involved. Global names are the functions in C#, with '_' for the dot.</summary>
    private const string Source = """
        function tostring(v)
          local s = metafield(v, "__tostring")(v)
          if type(s) == "number" then return s .. "" end
          if type(s) ~= "string" then error("the '__tostring' of this table has to return a text, but it returned a " .. type(s)) end
          return s
        end

        function pairs(t)
          local step, state, first = metafield(t, "__pairs")(t)
          return step, state, first
        end

        function next_item(t, i)
          i = i + 1
          local v = t[i]
          if v ~= nil then return i, v end
        end

        function print(...)
          local n, t = select("#", ...), {...}
          for i = 1, n do t[i] = tostring(t[i]) end
          return print(table_unpack(t, 1, n))
        end

        function format(form, ...)
          local n, t = select("#", ...), {...}
          for i = 1, n do
            if metafield(t[i], "__tostring") then t[i] = tostring(t[i]) end
          end
          return string_format(form, table_unpack(t, 1, n))
        end

        function concat(t, between, i, j)
          local parts, n = {}, 0
          for k = i or 1, j or #t do
            local v = t[k]
            if type(v) ~= "string" and type(v) ~= "number" then
              error("table.concat can only join texts and numbers, but entry " .. k .. " is a " .. type(v))
            end
            n = n + 1
            parts[n] = v
          end
          return table_concat(parts, between)
        end

        function insert(t, ...)
          local given, n = select("#", ...), #t + 1
          local at, v = ...
          if given == 1 then t[n] = at return end
          if given ~= 2 then error("table.insert needs a table, perhaps a position, and a value") end
          if at < 1 or at > n then error("table.insert: position " .. at .. " is not between 1 and " .. n) end
          for k = n, at + 1, -1 do t[k] = t[k - 1] end
          t[at] = v
        end

        function remove(t, at)
          local n = #t
          if at == nil then
            if n == 0 then return t[n] end
            at = n
          elseif at ~= n and (at < 1 or at > n + 1) and not (n == 0 and at == 0) then
            error("table.remove: position " .. at .. " is not between 1 and " .. n + 1)
          end
          local v = t[at]
          while at < n do
            t[at] = t[at + 1]
            at = at + 1
          end
          t[at] = nil
          return v
        end

        function unpack(t, i, j)
          local all, n = {}, 0
          for k = i or 1, j or #t do
            n = n + 1
            all[n] = t[k]
          end
          return table_unpack(all, 1, n)
        end

        function table.move(from, first, last, at, to)
          to = to or from
          if type(from) ~= "table" or type(to) ~= "table" then error("table.move needs a table") end
          if last >= first then
            if at > last or at <= first or to ~= from then
              for i = 0, last - first do to[at + i] = from[first + i] end
            else
              for i = last - first, 0, -1 do to[at + i] = from[first + i] end
            end
          end
          return to
        end

        -- Merging runs that get twice as long each time. It takes the same number of steps whatever 'before' says, so one that
        -- contradicts itself gives a strange order and nothing worse. Items that are equal stay in their order.
        function sort(t, before)
          local n, from, to = #t, {}, {}
          for i = 1, n do
            local v = t[i]
            if v == nil then error("table.sort needs a list without gaps, but entry " .. i .. " is nil") end
            from[i] = v
          end
          local width = 1
          while width < n do
            local start = 1
            while start <= n do
              local a, middle, last = start, start + width, start + 2 * width
              if middle > n + 1 then middle = n + 1 end
              if last > n + 1 then last = n + 1 end
              local b, out = middle, start
              while a < middle and b < last do
                local x, y, swap = from[a], from[b], nil
                if before then swap = before(y, x) else swap = y < x end
                if swap then to[out] = y b = b + 1 else to[out] = x a = a + 1 end
                out = out + 1
              end
              while a < middle do to[out] = from[a] a = a + 1 out = out + 1 end
              while b < last do to[out] = from[b] b = b + 1 out = out + 1 end
              start = last
            end
            from, to = to, from
            width = width * 2
          end
          for i = 1, n do t[i] = from[i] end
        end

        function string.gmatch(s, pattern, start)
          s, pattern, start = match_arguments(s, pattern, start)
          local last = nil
          local function pass(from, to, ...)
            if from == nil then start = #s + 2 return nil end
            start, last = to, to
            return ...
          end
          return function() return pass(find_next(s, pattern, start, last, false)) end
        end

        function gsub(s, pattern, with, most)
          local parts, n, count, at, last = {}, 0, 0, 1, nil
          local isTable, anchored = type(with) == "table", string_byte(pattern) == 94
          local function step(from, to, ...)
            if from == nil then return false end
            local v
            if isTable then v = with[(...)] else v = with(...) end
            if not v then v = string_sub(s, from, to - 1)
            elseif type(v) ~= "string" and type(v) ~= "number" then
              error("string.gsub can only put in texts and numbers, but was given a " .. type(v))
            end
            if from > at then n = n + 1 parts[n] = string_sub(s, at, from - 1) end
            n = n + 1
            parts[n] = v
            at, last = to, to
            return true
          end
          while (most == nil or count < most) and step(find_next(s, pattern, at, last, true)) do
            count = count + 1
            if anchored then break end
          end
          if at <= #s then parts[n + 1] = string_sub(s, at) end
          return table_concat(parts), count
        end

        function coroutine.wrap(f)
          local co = coroutine_create(f)
          return function(...) return resume_wrapped(co, ...) end
        end

        function require(name)
          local known = module(name)
          if known ~= nil then return known end
          return keep_module(name, load_module(name)(name))
        end

        function utf8.codes(s)
          return utf8_step, s, 0
        end
        """;
}
