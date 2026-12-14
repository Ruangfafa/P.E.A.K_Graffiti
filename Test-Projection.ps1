param([string]$GameDir = 'D:\SteamLibrary\steamapps\common\PEAK')
$ErrorActionPreference = "Stop"
$work = Join-Path $PSScriptRoot 'artifacts\obj\projection-check'
New-Item -ItemType Directory -Force -Path $work | Out-Null
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="../../../DecalProjection.cs" />
    <Reference Include="$GameDir\PEAK_Data\Managed\UnityEngine.CoreModule.dll" />
  </ItemGroup>
</Project>
"@ | Set-Content (Join-Path $work 'Check.csproj')
@"
using System;
using System.Collections.Generic;
using PeakGraffiti;
using UnityEngine;

var projection = new DecalProjection();
var faces = new List<DecalProjection.Face>();
void Quad(int id, float left, float right, float z1, float z2)
{
    Vector3 a = new(left,-.5f,z1), b = new(left,.5f,z1);
    Vector3 c = new(right,.5f,z2), d = new(right,-.5f,z2);
    projection.Add(id, a,b,c);
    projection.Add(id, c,d,a);
}
void Check(string name, double first, double second)
{
    projection.Visible(faces);
    var area = new double[2];
    foreach (var f in faces)
    {
        foreach (var p in new[]{f.A,f.B,f.C})
            if (Math.Abs(p.x)>.50001 || Math.Abs(p.y)>.50001 || Math.Abs(p.z)>.30001)
                throw new Exception("Outside decal bounds");
        area[f.Owner] += Math.Abs(Vector3.Cross(f.B-f.A, f.C-f.A).z)*.5;
    }
    if (Math.Abs(area[0]-first)>.0005 || Math.Abs(area[1]-second)>.0005)
        throw new Exception(name+" areas: "+area[0]+", "+area[1]);
    Console.WriteLine("PASS "+name);
    projection.Begin(.3f);
}
projection.Begin(.3f);
Quad(0,-1,.15f,0,0); Quad(1,.15f,1,0,0); Check("offset seam",.65,.35);
Quad(0,-.5f,0,-.25f,0); Quad(1,0,.5f,0,-.25f); Check("corner",.5,.5);
Quad(0,-.5f,.5f,0,0); Quad(1,-.2f,.2f,.15f,.15f); Check("foreground strip",.6,.4);
Quad(0,-.5f,.5f,-.1f,-.1f); Quad(1,-.5f,.5f,.1f,.1f); Check("fully hidden",0,1);
Quad(0,-.5f,.5f,0,0); Quad(1,-.5f,.5f,0,0); Check("coplanar",1,0);
Quad(0,-.5f,.5f,.2f,-.2f); Quad(1,-.5f,.5f,-.2f,.2f); Check("intersecting",.5,.5);
Quad(0,-.5f,-.1f,0,0); Quad(1,.1f,.5f,0,0); Check("air gap",.4,.4);
Quad(0,-.5f,0,0,0); Quad(1,0,.5f,-.6f,-.6f); Check("distant wall",.5,0);
Quad(0,-.5f,.5f,0,0);
for(int y=0;y<16;y++)
for(int x=0;x<8;x++)
{
    Vector3 a = new(x/16f-.5f,y/16f-.5f,.1f);
    Vector3 b = a + Vector3.right/16, c = a + Vector3.up/16, d = b + Vector3.up/16;
    projection.Add(1,a,b,c);
    projection.Add(1,c,b,d);
}
Check("terrain occluding half of a single panel",.5,.5);
"@ | Set-Content (Join-Path $work 'Program.cs')
dotnet run --project (Join-Path $work 'Check.csproj') -p:ImportDirectoryBuildProps=false -p:ImportDirectoryBuildTargets=false
if ($LASTEXITCODE -ne 0) { throw 'Projection tests failed' }
