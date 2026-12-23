using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>A linked GL program built from the embedded files in <c>Shaders/</c>.
/// Lines of the form <c>#include "file"</c> are expanded once per program.</summary>
internal sealed class ShaderProgram : IDisposable
{
    private readonly GL _gl;
    private readonly uint _handle;
    private readonly Dictionary<string, int> _locations = new(StringComparer.Ordinal);
    internal string Name { get; }

    private Func<ShaderProgram>? _second; private ShaderProgram? _twin;
    /// <summary>The same program for a world under two suns (TWIN in body.glsl). Made when first asked for, so a system with one sun never pays for it.</summary>
    internal ShaderProgram Twin => _twin ??= _second!();

    private ShaderProgram(GL gl, string name, params (ShaderType Type, string Source)[] stages)
    {
        _gl = gl; Name = name; _handle = gl.CreateProgram();
        var shaders = new List<uint>();
        foreach (var (type, source) in stages)
        {
            uint shader = gl.CreateShader(type); gl.ShaderSource(shader, source); gl.CompileShader(shader);
            gl.GetShader(shader, ShaderParameterName.CompileStatus, out int ok);
            if (ok == 0) throw new InvalidOperationException($"{name} ({type}): {gl.GetShaderInfoLog(shader)}");
            gl.AttachShader(_handle, shader); shaders.Add(shader);
        }
        gl.LinkProgram(_handle); gl.GetProgram(_handle, ProgramPropertyARB.LinkStatus, out int linked);
        if (linked == 0) throw new InvalidOperationException($"{name}: {gl.GetProgramInfoLog(_handle)}");
        foreach (uint shader in shaders) { gl.DetachShader(_handle, shader); gl.DeleteShader(shader); }
    }

    internal static ShaderProgram Graphics(GL gl, string vertex, string fragment, params string[] defines) =>
        new(gl, $"{vertex}+{fragment}", (ShaderType.VertexShader, Load(vertex, defines)), (ShaderType.FragmentShader, Load(fragment, defines))) { _second = () => Graphics(gl, vertex, fragment, [.. defines, "TWIN"]) };
    internal static ShaderProgram Fullscreen(GL gl, string fragment, params string[] defines) => Graphics(gl, "fullscreen.vert", fragment, defines);
    internal static ShaderProgram Compute(GL gl, string file, params string[] defines) => new(gl, file, (ShaderType.ComputeShader, Load(file, defines))) { _second = () => Compute(gl, file, [.. defines, "TWIN"]) };

    /// <summary>Full GLSL text of a stage with includes and defines expanded.</summary>
    internal static string Load(string file, params string[] defines)
    {
        var text = new StringBuilder("#version 460 core\n");
        foreach (string define in defines) text.Append("#define ").Append(define).Append('\n');
        Append(text, file, new HashSet<string>(StringComparer.Ordinal));
        return text.ToString();
    }

    private static void Append(StringBuilder text, string file, HashSet<string> seen)
    {
        if (!seen.Add(file)) return;
        using var stream = typeof(ShaderProgram).Assembly.GetManifestResourceStream(file) ?? throw new FileNotFoundException($"No embedded shader '{file}'.");
        using var reader = new StreamReader(stream);
        int line = 0;
        while (reader.ReadLine() is { } row)
        {
            line++;
            if (row.StartsWith("#include \"", StringComparison.Ordinal)) { Append(text, row[10..row.LastIndexOf('"')], seen); text.Append("#line ").Append(line + 1).Append('\n'); }
            else text.Append(row).Append('\n');
        }
    }

    internal ShaderProgram Use() { _gl.UseProgram(_handle); return this; }
    private int At(string name)
    {
        if (!_locations.TryGetValue(name, out int location)) _locations[name] = location = _gl.GetUniformLocation(_handle, name);
        return location;
    }
    internal void Set(string name, int value) => _gl.ProgramUniform1(_handle, At(name), value);
    internal void Set(string name, int x, int y, int z) => _gl.ProgramUniform3(_handle, At(name), x, y, z);
    internal void Set(string name, float value) => _gl.ProgramUniform1(_handle, At(name), value);
    internal void Set(string name, Vector2 value) => _gl.ProgramUniform2(_handle, At(name), value.X, value.Y);
    internal void Set(string name, Vector3 value) => _gl.ProgramUniform3(_handle, At(name), value.X, value.Y, value.Z);
    internal void Set(string name, Vector4 value) => _gl.ProgramUniform4(_handle, At(name), value.X, value.Y, value.Z, value.W);
    // System.Numerics is row-major with row vectors; uploading without transposing gives
    // GLSL the column-vector form of the same matrix.
    internal unsafe void Set(string name, Matrix4x4 value) => _gl.ProgramUniformMatrix4(_handle, At(name), 1, false, (float*)&value);
    internal unsafe void Set(string name, ReadOnlySpan<Vector3> values)
    { fixed (Vector3* p = values) _gl.ProgramUniform3(_handle, At(name), (uint)values.Length, (float*)p); }

    internal unsafe void Set(string name, ReadOnlySpan<Vector4> values)
    { fixed (Vector4* p = values) _gl.ProgramUniform4(_handle, At(name), (uint)values.Length, (float*)p); }

    public void Dispose() { _twin?.Dispose(); _twin = null; _gl.DeleteProgram(_handle); }
}
