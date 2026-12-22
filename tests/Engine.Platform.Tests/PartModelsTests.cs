using System;
using System.Linq;
using System.Numerics;
using Demo.Sandbox;
using Xunit;

namespace Engine.Platform.Tests;

public class PartModelsTests
{
    [Fact]
    public void RadialSeparatorsHaveShallowBracketAndBoltGeometryAtEverySize()
    {
        var catalog = SandboxSession.LoadCatalog();
        foreach (var size in Enum.GetValues<PartSize>())
        {
            var part = Assert.Single(catalog.Parts, p => p.Kind == PartKind.RadialDecoupler && p.Top == size);
            var model = PartModels.Create(part);
            double diameter = PartCatalog.Diameter(size);
            var positions = model.SelectMany(s => s.Mesh.Positions).ToArray();
            Assert.Equal(12, model.Count); // Two plates, two release rails, eight hex bolts.
            Assert.InRange(Math.Abs(positions.Max(p=>p.X)-.1*diameter), 0, 1e-6);
            Assert.InRange(Math.Abs(positions.Min(p=>p.X)+.1*diameter), 0, 1e-6);
            Assert.InRange(Math.Abs(positions.Max(p=>p.Z)-.22*diameter), 0, 1e-6);
            Assert.InRange(Math.Abs(positions.Max(p=>p.Y)-PartModels.Height(part)), 0, 1e-6);
            Assert.Equal(2, model.Count(s => s.Color.X > .8f && s.Color.Y < .5f));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EntireCatalogHasFiniteBoundedNondegenerateFrontFacingMeshes(bool deployed)
    {
        foreach (var part in SandboxSession.LoadCatalog().Parts)
        {
            var sections = PartModels.Create(part,deployed);
            Assert.NotEmpty(sections);
            Assert.InRange(sections.Sum(s => s.Mesh.TriangleCount), 1, 3999);
            double height = PartModels.Height(part);
            double radius = Math.Max(PartCatalog.Diameter(part.Top), PartCatalog.Diameter(part.Bottom))/2;
            double minimumY = part.Kind == PartKind.LandingGear && deployed ? -2.8*radius : 0;
            if (part.Kind == PartKind.LandingGear && deployed) radius *= 1.8;
            var positions = sections.SelectMany(s => s.Mesh.Positions).ToArray();
            Assert.InRange(Math.Abs(positions.Min(p => p.Y)-minimumY), 0, 1e-6);
            Assert.InRange(Math.Abs(positions.Max(p => p.Y)-height), 0, 1e-6);
            foreach (var section in sections)
            {
                section.Mesh.Validate();
                var mesh = section.Mesh;
                Assert.InRange(section.Color.W, 0, 1);
                foreach (var p in mesh.Positions)
                {
                    Assert.True(float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z));
                    Assert.InRange(p.Y, minimumY-1e-6, height+1e-6);
                    Assert.InRange(Math.Sqrt(p.X*p.X+p.Z*p.Z), 0, radius*1.003+1e-6);
                }
                foreach (var normal in mesh.Normals)
                    Assert.InRange(normal.Length(), .99999f, 1.00001f);
                for (int i=0; i<mesh.Indices.Length; i+=3)
                {
                    int a=(int)mesh.Indices[i], b=(int)mesh.Indices[i+1], c=(int)mesh.Indices[i+2];
                    Vector3 cross=Vector3.Cross(mesh.Positions[b]-mesh.Positions[a],mesh.Positions[c]-mesh.Positions[a]);
                    Assert.True(cross.LengthSquared()>1e-18f, part.Id);
                    Assert.True(Vector3.Dot(cross,mesh.Normals[a])>0, part.Id);
                }
            }
        }
    }

    [Fact]
    public void GearDeploymentClearsEveryEngineAndRetractionFitsItsInlineEnvelope()
    {
        var catalog=SandboxSession.LoadCatalog();
        foreach (var part in catalog.Parts.Where(p=>p.Kind==PartKind.LandingGear))
        {
            double diameter=PartCatalog.Diameter(part.Bottom);
            var deployed=PartModels.Create(part,true).SelectMany(s=>s.Mesh.Positions).ToArray();
            var retracted=PartModels.Create(part,false).SelectMany(s=>s.Mesh.Positions).ToArray();
            Assert.InRange(Math.Abs(deployed.Min(p=>p.Y)+1.4*diameter),0,1e-6);
            Assert.InRange(Math.Abs(deployed.Max(p=>Math.Sqrt(p.X*p.X+p.Z*p.Z))-.9*diameter),0,1e-6);
            Assert.All(retracted,p=>Assert.InRange(Math.Sqrt(p.X*p.X+p.Z*p.Z),0,.5*diameter+1e-6));
            Assert.All(retracted,p=>Assert.InRange(p.Y,0,PartModels.Height(part)+1e-6));
            foreach (var engine in catalog.Parts.Where(p=>p.Kind==PartKind.Engine && p.Top==part.Bottom))
                Assert.True(deployed.Min(p=>p.Y)<-PartModels.Height(engine));
            Assert.Equal(deployed,PartModels.Create(part).SelectMany(s=>s.Mesh.Positions).ToArray());
        }
    }

    [Fact]
    public void NozzlesHaveOpenExhaustAndDistinctRoleSilhouettes()
    {
        var catalog = SandboxSession.LoadCatalog();
        foreach (var size in Enum.GetValues<PartSize>())
        {
            var starter = PartModels.Create(catalog[$"starter-{size}"]);
            var vacuum = PartModels.Create(catalog[$"vacuum-{size}"]);
            var heavy = PartModels.Create(catalog[$"heavy-{size}"]);
            double MouthRadius(System.Collections.Generic.IReadOnlyList<PartModelSection> model) =>
                model.SelectMany(s => s.Mesh.Positions).Where(p => p.Y == 0).Max(p => Math.Sqrt(p.X*p.X+p.Z*p.Z));
            Assert.True(MouthRadius(vacuum)>MouthRadius(starter)*1.3);
            Assert.True(PartModels.Height(catalog[$"vacuum-{size}"])>PartModels.Height(catalog[$"starter-{size}"]));
            Assert.Equal(7,heavy.Count); // mount, chamber, four separate bells, accent
            foreach (var section in starter.Concat(vacuum))
                Assert.DoesNotContain(section.Mesh.Positions,p => p.Y == 0 && p.X == 0 && p.Z == 0);
        }
    }

    [Fact]
    public void TankFacesPointOutAndAdaptersMatchBothNominalPorts()
    {
        var catalog = SandboxSession.LoadCatalog();
        foreach (var part in catalog.Parts.Where(p => p.Kind is PartKind.Tank or PartKind.Adapter))
        {
            var mesh = PartModels.Create(part)[0].Mesh;
            for (int i=0;i<mesh.VertexCount;i++)
            {
                var p=mesh.Positions[i]; var n=mesh.Normals[i];
                if (Math.Abs(n.Y)<.9f)
                    Assert.True(n.X*p.X+n.Z*p.Z>0);
            }
            if (part.Kind != PartKind.Adapter) continue;
            double RadiusAt(double y) => mesh.Positions.Where(p=>Math.Abs(p.Y-y)<1e-6)
                .Max(p=>Math.Sqrt(p.X*p.X+p.Z*p.Z));
            Assert.InRange(Math.Abs(RadiusAt(0)-PartCatalog.Diameter(part.Bottom)/2),0,1e-6);
            Assert.InRange(Math.Abs(RadiusAt(PartModels.Height(part))-PartCatalog.Diameter(part.Top)/2),0,1e-6);
        }
    }
}
