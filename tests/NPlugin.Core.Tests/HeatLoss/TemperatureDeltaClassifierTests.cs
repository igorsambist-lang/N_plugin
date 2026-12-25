using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class TemperatureDeltaClassifierTests
{
    [Fact]
    public void ГраницаСНаружнымВоздухом_ВсегдаНаружная()
    {
        Assert.Equal(ConstructionClass.Exterior,
            TemperatureDeltaClassifier.Classify(20.0, null, adjacentIsExterior: true));
    }

    [Fact]
    public void НетСмежногоПространства_ТребуетПроверки()
    {
        Assert.Equal(ConstructionClass.RequiresCheck,
            TemperatureDeltaClassifier.Classify(20.0, null, adjacentIsExterior: false));
    }

    [Fact]
    public void НеЗаполненаТемпература_ТребуетПроверки()
    {
        Assert.Equal(ConstructionClass.RequiresCheck,
            TemperatureDeltaClassifier.Classify(null, 18.0, adjacentIsExterior: false));
    }

    [Fact]
    public void ПерепадРавенПорогу_Внутренняя()
    {
        Assert.Equal(ConstructionClass.Interior,
            TemperatureDeltaClassifier.Classify(20.0, 16.0, adjacentIsExterior: false));
    }

    [Fact]
    public void ПерепадБольшеПорога_ДляБолееТёплого()
    {
        Assert.Equal(ConstructionClass.ForWarmerRoom,
            TemperatureDeltaClassifier.Classify(20.0, 14.9, adjacentIsExterior: false));
    }

    [Fact]
    public void ПорогНастраиваемый()
    {
        Assert.Equal(ConstructionClass.ForWarmerRoom,
            TemperatureDeltaClassifier.Classify(20.0, 16.0, adjacentIsExterior: false, threshold: 3.0));
    }

    [Theory]
    [InlineData(ConstructionClass.Exterior, false, true)]
    [InlineData(ConstructionClass.Interior, false, true)]
    [InlineData(ConstructionClass.ForWarmerRoom, true, true)]
    [InlineData(ConstructionClass.ForWarmerRoom, false, false)]
    [InlineData(ConstructionClass.RequiresCheck, true, false)]
    public void CountsForRoom_УчитываетТолькоБолееТёплоеПомещение(ConstructionClass cls, bool roomIsWarmer, bool expected)
    {
        Assert.Equal(expected, TemperatureDeltaClassifier.CountsForRoom(cls, roomIsWarmer));
    }
}
