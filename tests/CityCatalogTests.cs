using Aiursoft.EmployeeCenter.Services.Expenses;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class CityCatalogTests
{
    private readonly CityCatalogService _service = new();

    [TestMethod]
    public void CatalogIsCompleteStableAndUnique()
    {
        Assert.HasCount(361, _service.Cities);
        Assert.AreEqual(_service.Cities.Count, _service.Cities.Select(city => city.Code).Distinct().Count());
        Assert.IsTrue(_service.Cities.All(city => city.Code.Length == 6));
        Assert.HasCount(337, _service.Cities.Where(city => city.Code.All(char.IsDigit)));

        var suzhou = _service.Resolve("320500");
        Assert.IsNotNull(suzhou);
        Assert.AreEqual("苏州市", suzhou.Name);
        Assert.AreEqual("江苏省", suzhou.Province);
        Assert.AreEqual("suzhou", suzhou.Pinyin);
        Assert.AreEqual("sz", suzhou.Initials);
        Assert.AreEqual("苏州市 · 江苏省", suzhou.Label);

        var shanghai = _service.Resolve("310000");
        Assert.IsNotNull(shanghai);
        Assert.AreEqual("上海市", shanghai.Name);
        Assert.AreEqual("上海市", shanghai.Province);

        var league = _service.Resolve("152500");
        Assert.IsNotNull(league);
        Assert.AreEqual("锡林郭勒盟", league.Name);
        Assert.AreEqual("内蒙古自治区", league.Province);
        Assert.AreEqual("xilinguoleimeng", league.Pinyin);

        var autonomousPrefecture = _service.Resolve("513200");
        Assert.IsNotNull(autonomousPrefecture);
        Assert.AreEqual("阿坝藏族羌族自治州", autonomousPrefecture.Name);
        Assert.AreEqual("四川省", autonomousPrefecture.Province);

        var taipei = _service.Resolve("TW-TPE");
        Assert.IsNotNull(taipei);
        Assert.AreEqual("台北市", taipei.Name);
        Assert.AreEqual("台湾省", taipei.Province);
        Assert.AreEqual("台北市 · 台湾省", taipei.Label);
        Assert.AreEqual("香港特别行政区", _service.Resolve("HK-HKG")?.Name);
        Assert.AreEqual("澳门特别行政区", _service.Resolve("MO-MFM")?.Name);
    }

    [TestMethod]
    public void SearchSupportsChinesePinyinInitialsProvinceAndNormalization()
    {
        Assert.AreEqual("320500", _service.Search("苏州").First().Code);
        Assert.AreEqual("320500", _service.Search("suzhou").First().Code);
        Assert.AreEqual("320500", _service.Search("sz").First().Code);
        Assert.AreEqual("320500", _service.Search(" SU-ZHOU ").First().Code);
        Assert.AreEqual("320500", _service.Search("Su ' Zhou").First().Code);
        Assert.IsTrue(_service.Search("江苏").All(city => city.Province == "江苏省"));
        Assert.IsTrue(_service.Search("jiangsu").All(city => city.Province == "江苏省"));
        Assert.AreEqual("320500", _service.Search("320500").Single().Code);
        Assert.AreEqual("TW-TPE", _service.Search("台北").First().Code);
        Assert.AreEqual("TW-TPE", _service.Search("臺北").First().Code);
        Assert.AreEqual("TW-TPE", _service.Search("taipei").First().Code);
        Assert.AreEqual("TW-TPE", _service.Search("tb").First().Code);
        Assert.HasCount(22, _service.Search("台湾", 50));
        Assert.HasCount(22, _service.Search("臺灣", 50));
        Assert.AreEqual("HK-HKG", _service.Search("hong kong").First().Code);
        Assert.AreEqual("MO-MFM", _service.Search("澳門").First().Code);
    }

    [TestMethod]
    public void SearchIsBoundedOrderedAndRejectsEmptyResolution()
    {
        Assert.IsEmpty(_service.Search(null));
        Assert.IsEmpty(_service.Search("  "));
        Assert.IsNull(_service.Resolve(null));
        Assert.IsNull(_service.Resolve("999999"));
        Assert.HasCount(3, _service.Search("市", 3));
        Assert.HasCount(CityCatalogService.MaximumLimit, _service.Search("市", 999));
        CollectionAssert.AreEqual(
            _service.Search("江苏", 20).Select(city => city.Code).OrderBy(code => code, StringComparer.Ordinal).ToList(),
            _service.Search("江苏", 20).Select(city => city.Code).ToList());
    }
}
