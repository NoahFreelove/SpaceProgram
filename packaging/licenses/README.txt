What comes with Space Program and was made by other people
==========================================================

Component             Version    Files                              Licence
.NET runtime          (*)        game/System.*, game/Microsoft.*,   MIT: dotnet.txt; and what it contains itself:
                                 game/lib*.so not named below       dotnet-third-party.txt
Silk.NET              2.23.0     game/Silk.NET.*                    MIT: Silk.NET.txt
GLFW                  3.4        game/libglfw.so.3                  zlib: GLFW.txt
OpenAL Soft           1.23.1     game/libopenal.so                  LGPL 2 or later: OpenAL-Soft-LGPL-2.txt; parts of it
                                                                    BSD: OpenAL-Soft-BSD-3-Clause.txt
Dear ImGui            1.90.8     game/libcimgui.so                  MIT: Dear-ImGui.txt
cimgui                1.90.8     game/libcimgui.so                  MIT: cimgui.txt
ImGui.NET             1.90.8.1   game/ImGui.NET.dll                 MIT: ImGui.NET.txt
StbImageSharp         2.30.16    game/StbImageSharp.dll             Unlicense or MIT: StbImageSharp.txt
SharpGLTF             1.0.7      game/SharpGLTF.*                   MIT: SharpGLTF.txt
Inter (typeface)      4.001      game/content/core/assets/fonts     SIL OFL 1.1: Inter.txt

(*) See "includedFrameworks" in game/SpaceProgram.runtimeconfig.json.

OpenAL Soft is a separate library that the game loads when it starts. You may replace game/libopenal.so with a
build of your own. Its source code is at https://github.com/kcat/openal-soft/tree/1.23.1 and the build that is
included here comes from the NuGet package Silk.NET.OpenAL.Soft.Native 1.23.1.

Space Program itself is offered under the MIT licence: SpaceProgram.txt.
