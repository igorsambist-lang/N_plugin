using System.IO;
using System.Linq;
using System.Text;
using NPlugin.Core.Clash;
using Xunit;

namespace NPlugin.Core.Tests;

public class NavisworksClashReportTests
{
    [Fact]
    public void Read_ЧитаетПроверкиЭлементыИКоординаты()
    {
        const string xml = @"<exchange units='m'><batchtest><clashtests><clashtest name='ОВ против АР'>
<clashresults><clashresult name='Clash 1' status='new' distance='-0.025'>
<description>Воздуховод в стене</description><clashpoint><pos3f x='10.5' y='20' z='3.5'/></clashpoint>
<clashobjects>
<clashobject><pathlink><node>ОВ.nwc</node><node>Воздуховоды</node></pathlink><objectattribute><name>Element ID</name><value>1023456</value></objectattribute><smarttags><smarttag><name>Item Name</name><value>Воздуховод 300x200</value></smarttag></smarttags></clashobject>
<clashobject><pathlink><node>АР.nwc</node><node>Стены</node></pathlink><objectattribute><name>Element ID</name><value>2054321</value></objectattribute></clashobject>
</clashobjects></clashresult></clashresults></clashtest></clashtests></batchtest></exchange>";

        var report = Read(xml);
        var result = report.Tests.Single().Results.Single();

        Assert.Equal("ОВ против АР", report.Tests[0].Name);
        Assert.Equal(1023456, result.Objects[0].ElementId);
        Assert.Equal("ОВ.nwc", result.Objects[0].ModelName);
        Assert.Equal("Воздуховод 300x200", result.Objects[0].ItemName);
        Assert.Equal(10.5 / 0.3048, result.PointXFeet.Value, 6);
        Assert.Equal("Воздуховод в стене", result.Description);
    }

    [Fact]
    public void Read_РазворачиваетГруппыИНеУгадываетОтсутствующийId()
    {
        const string xml = @"<exchange units='mm'><batchtest><clashtests><clashtest name='Тест'><clashresults>
<clashgroup name='Группа'><clashresults><clashresult name='Конфликт 1'><clashobjects><clashobject>
<objectattribute><name>GUID</name><value>12345</value></objectattribute></clashobject></clashobjects>
<clashpoint><pos3f x='304.8' y='0' z='0'/></clashpoint></clashresult></clashresults></clashgroup>
</clashresults></clashtest></clashtests></batchtest></exchange>";

        var result = Read(xml).Tests.Single().Results.Single();

        Assert.Equal("Группа", result.GroupName);
        Assert.Null(result.Objects.Single().ElementId);
        Assert.Equal(1.0, result.PointXFeet.Value, 6);
    }

    [Fact]
    public void Read_ОтклоняетXmlБезПроверок()
    {
        Assert.Throws<InvalidDataException>(() => Read("<exchange units='m'/>"));
    }

    [Theory]
    [InlineData("uin", 12000000)]
    [InlineData("mils", 12000)]
    [InlineData("ft", 1)]
    [InlineData("mm", 304.8)]
    [InlineData("in", 12)]
    public void Read_OneFootInSupportedUnits(string units, double value)
    {
        var xml = System.FormattableString.Invariant(
            $"<exchange units='{units}'><clashtest><clashresults><clashresult><clashpoint><pos3f x='{value}' y='0' z='0'/></clashpoint></clashresult></clashresults></clashtest></exchange>");
        Assert.Equal(1.0, Read(xml).Tests.Single().Results.Single().PointXFeet.Value, 7);
    }

    [Fact]
    public void Load_ReadsSidecarIdentityAndComments()
    {
        var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "NPluginXmlTests_" + System.Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        var path = System.IO.Path.Combine(directory, "report.xml");
        try
        {
            System.IO.File.WriteAllText(path, "<exchange units='m'><clashtest name='T'><clashresults><clashresult guid='C1' status='approved'><comments><comment author='coord'><body>Согласовано</body></comment></comments><clashobjects><clashobject/><clashobject/></clashobjects></clashresult></clashresults></clashtest></exchange>");
            System.IO.File.WriteAllText(path + ".nplugin.json", Json.Serialize(new ClashExchangeMetadata
            {
                ProjectId = "P1",
                RunId = "R1",
                SourceRevision = "rev12",
                Tests = new System.Collections.Generic.List<ClashExchangeTestMetadata>
                {
                    new ClashExchangeTestMetadata
                    {
                        TestId = "T07",
                        Name = "T",
                        Kind = "Hard",
                        Results = new System.Collections.Generic.List<ClashExchangeResultMetadata>
                        {
                            new ClashExchangeResultMetadata
                            {
                                NativeGuid = "C1",
                                Objects = new System.Collections.Generic.List<ClashExchangeObjectMetadata>
                                {
                                    new ClashExchangeObjectMetadata { UniqueId = "uid-a", LinkInstanceId = "10" },
                                    new ClashExchangeObjectMetadata { UniqueId = "uid-b", ElementId = 20 },
                                },
                            },
                        },
                    },
                },
            }));

            var report = NavisworksClashReportReader.Load(path);
            var result = report.Tests.Single().Results.Single();

            Assert.Equal("P1", report.ProjectId);
            Assert.Equal("T07", report.Tests[0].TestId);
            Assert.Equal("uid-a", result.Objects[0].UniqueId);
            Assert.Equal("10", result.Objects[0].LinkInstanceId);
            Assert.Equal(20, result.Objects[1].ElementId);
            Assert.Equal("Согласовано", result.Comments.Single().Body);
        }
        finally { System.IO.Directory.Delete(directory, true); }
    }

    private static NavisworksClashReport Read(string xml)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        return NavisworksClashReportReader.Read(stream);
    }
}
