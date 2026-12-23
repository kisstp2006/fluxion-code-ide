// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Client;

/// <summary>What is changed in the text of a project, and that nothing else is.</summary>
internal static class ProjectTexts
{
    private static readonly string App = """
        <Project Sdk="Microsoft.NET.Sdk">

          <!-- How it is made. -->
          <PropertyGroup>
            <OutputType>Exe</OutputType>
            <TargetFramework>net10.0</TargetFramework>   <!-- the newest -->
          </PropertyGroup>
          <PropertyGroup Condition="'$(Configuration)' == 'Release'">
            <Nullable>disable</Nullable>
          </PropertyGroup>

          <ItemGroup>
            <PackageReference Include="First" Version="1.0.0" />
            <PackageReference Include="Second"
                              Version="2.0.0">
              <PrivateAssets>all</PrivateAssets>
            </PackageReference>
          </ItemGroup>

        </Project>

        """.ReplaceLineEndings("\n");

    public static void Properties()
    {
        var text = new ProjectText(App);
        Equal("Exe", text.Property("OutputType"));
        // One that only counts under a condition is not the project's own.
        Equal(null, text.Property("Nullable"));

        text.SetProperty("OutputType", "WinExe");
        Equal(App.Replace(">Exe<", ">WinExe<"), text.Text);
        text.SetProperty("OutputType", "Exe");
        Equal(App, text.Text);

        text.SetProperty("Nullable", "enable");
        Equal(App.Replace("<!-- the newest -->\n", "<!-- the newest -->\n    <Nullable>enable</Nullable>\n"), text.Text);
        Equal("enable", text.Property("Nullable"));
        text.SetProperty("Nullable", null);
        Equal(App, text.Text);
        text.SetProperty("Nullable", null);
        Equal(App, text.Text);

        text.SetProperty("Description", "Salt & <pepper>");
        Equal(true, text.Text.Contains("    <Description>Salt &amp; &lt;pepper&gt;</Description>\n  </PropertyGroup>", StringComparison.Ordinal));
        Equal("Salt & <pepper>", text.Property("Description"));

        text = new ProjectText(App);
        Equal("net10.0", text.Frameworks);
        text.Frameworks = "net10.0;net11.0";
        Equal(App.Replace("<TargetFramework>net10.0</TargetFramework>", "<TargetFrameworks>net10.0;net11.0</TargetFrameworks>"), text.Text);
        text.Frameworks = "net11.0";
        Equal(App.Replace("net10.0", "net11.0"), text.Text);

        text = new ProjectText("<Project Sdk=\"Microsoft.NET.Sdk\">\n</Project>\n");
        text.SetProperty("Nullable", "enable");
        Equal("<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <Nullable>enable</Nullable>\n  </PropertyGroup>\n</Project>\n", text.Text);
        text = new ProjectText("<Project Sdk=\"Microsoft.NET.Sdk\" />");
        text.SetProperty("Nullable", "enable");
        Equal("<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <Nullable>enable</Nullable>\n  </PropertyGroup>\n</Project>", text.Text);
        text = new ProjectText("<Project>\n\t<PropertyGroup><LangVersion>14</LangVersion></PropertyGroup>\n</Project>");
        text.SetProperty("Nullable", "enable");
        Equal("<Project>\n\t<PropertyGroup><LangVersion>14</LangVersion><Nullable>enable</Nullable></PropertyGroup>\n</Project>", text.Text);
    }

    public static void Items()
    {
        var text = new ProjectText(App);
        Equal("First 1.0.0, Second 2.0.0", string.Join(", ", text.Items("PackageReference").Select(item => $"{item.Include} {item["Version"]}")));
        Equal("all", text.Items("PackageReference").Last()["PrivateAssets"]);

        text.AddItem("PackageReference", "Third", ("Version", "3.0.0"));
        Equal(App.Replace("    </PackageReference>\n", "    </PackageReference>\n    <PackageReference Include=\"Third\" Version=\"3.0.0\" />\n"), text.Text);
        text.RemoveItem("PackageReference", "third");
        Equal(App, text.Text);

        text.SetItem("PackageReference", "Second", "Version", "2.1.0");
        Equal(App.Replace("\"2.0.0\"", "\"2.1.0\""), text.Text);
        text.SetItem("PackageReference", "Second", "Version", null);
        Equal(App.Replace("\n                      Version=\"2.0.0\"", ""), text.Text);
        text.SetItem("PackageReference", "Second", "PrivateAssets", "none");
        Equal("none", text.Items("PackageReference").Last()["PrivateAssets"]);
        text.SetItem("PackageReference", "First", "VersionOverride", "1.2.0");
        Equal(true, text.Text.Contains("<PackageReference Include=\"First\" Version=\"1.0.0\" VersionOverride=\"1.2.0\" />", StringComparison.Ordinal));

        // The first of its kind gets a group of its own, and the last takes it along.
        text = new ProjectText(App);
        text.AddItem("ProjectReference", @"..\Library\Library.csproj");
        Equal(App.Replace("  </ItemGroup>\n", "  </ItemGroup>\n\n  <ItemGroup>\n    <ProjectReference Include=\"..\\Library\\Library.csproj\" />\n  </ItemGroup>\n"), text.Text);
        text.RemoveItem("ProjectReference", @"..\Library\Library.csproj");
        Equal(App, text.Text);
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"Expected\n{expected}\nbut got\n{actual}");
    }
}
