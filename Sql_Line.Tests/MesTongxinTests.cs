using NUnit.Framework;
using MESApiSource;
using Sql_Line.Helpers;
using Sql_Line.Models;

namespace Sql_Line.Tests
{
    [TestFixture]
    public class MesTestValueParserTests
    {
        [Test]
        public void ParseFirstValueFromDescription_TakesFirstSegment()
        {
            var value = MesTestValueParser.ParseFirstValueFromDescription("3.31}3.60}3.00}");
            Assert.That(value, Is.EqualTo(3.31m));
        }

        [Test]
        public void ParseFirstValue_WhenResultFalse_ReturnsNull()
        {
            var result = new API_Result { Result = false };
            Assert.That(MesTestValueParser.ParseFirstValue(result), Is.Null);
        }

        [Test]
        public void ParseFirstValue_WhenNull_ReturnsNull()
        {
            Assert.That(MesTestValueParser.ParseFirstValue(null), Is.Null);
        }
    }

    [TestFixture]
    public class MesSyncStatusHelperTests
    {
        [Test]
        public void Resolve_AllOk_IsSuccess()
        {
            Assert.That(MesSyncStatusHelper.Resolve(12, 0), Is.EqualTo(MesSyncStatus.Success));
        }

        [Test]
        public void Resolve_AllFail_IsFailed()
        {
            Assert.That(MesSyncStatusHelper.Resolve(0, 12), Is.EqualTo(MesSyncStatus.Failed));
        }

        [Test]
        public void Resolve_Mixed_IsPartial()
        {
            Assert.That(MesSyncStatusHelper.Resolve(6, 6), Is.EqualTo(MesSyncStatus.Partial));
        }
    }
}
