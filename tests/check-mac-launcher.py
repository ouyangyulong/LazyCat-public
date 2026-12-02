"""Exercise the actual launcher against isolated projects with the real .NET SDK."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

root = Path(__file__).resolve().parents[1]
with tempfile.TemporaryDirectory(prefix="LazyCat 启动 ' 验证 ") as area:
    project = Path(area)
    launcher = project / "run-mac.command"
    shutil.copy2(root / "run-mac.command", launcher)
    main = project / "src/LazyCat"
    dependency = project / "src/Dependency"
    main.mkdir(parents=True)
    dependency.mkdir()
    (main / "LazyCat.csproj").write_text('''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
<OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
</PropertyGroup><ItemGroup><ProjectReference Include="../Dependency/Dependency.csproj" /></ItemGroup></Project>''')
    (dependency / "Dependency.csproj").write_text('''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
<TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>''')
    code = main / "Program.cs"
    code.write_text('System.Console.WriteLine("RUN v1 " + Value.Text + " " + string.Join("|", args));')
    value = dependency / "Value.cs"
    value.write_text('public class Value { public static string Text => "dep1"; }')
    env = dict(os.environ)
    env["PATH"] = str(Path.home() / ".dotnet") + os.pathsep + env["PATH"]
    def run(expected=None, fail=False):
        result = subprocess.run([str(launcher), "中文 空格", "a'b"], cwd="/", env=env,
                                text=True, capture_output=True, timeout=90)
        if fail:
            assert result.returncode != 0 and "RUN " not in result.stdout, result.stdout + result.stderr
        else:
            assert result.returncode == 0 and expected in result.stdout, result.stdout + result.stderr
        return result
    run("RUN v1 dep1 中文 空格|a'b")
    print("PASS: missing output builds successfully; path, cwd and arguments are preserved")
    run("RUN v1 dep1")
    print("PASS: existing output launches after an incremental build")
    code.write_text(code.read_text().replace("RUN v1", "RUN v2"))
    run("RUN v2 dep1")
    print("PASS: edited source replaces existing output")
    value.write_text(value.read_text().replace("dep1", "dep2"))
    run("RUN v2 dep2")
    print("PASS: referenced project changes reach the running program")
    (project / "Directory.Build.targets").write_text('''<Project><Target Name="LauncherFixture" BeforeTargets="CoreCompile">
<WriteLinesToFile File="$(MSBuildProjectDirectory)/../../targets-observed.txt" Lines="updated" Overwrite="true" />
</Target></Project>''')
    run("RUN v2 dep2")
    assert (project / "targets-observed.txt").read_text().strip() == "updated"
    print("PASS: MSBuild targets outside the application directory are evaluated")
    code.write_text("deliberately invalid C#")
    run(fail=True)
    print("PASS: compile failure never launches the previously valid DLL")
    code.unlink()
    run(fail=True)
    print("PASS: deleted entry source never falls back to the old executable")
