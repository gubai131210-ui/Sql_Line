using NUnit.Framework;
using Sql_Line.Helpers;

namespace Sql_Line.Tests
{
    [TestFixture]
    public sealed class SnFactoryHelperTests
    {
        [Test]
        public void TryGetCode_FansterAndHuaxin_Examples()
        {
            Assert.That(SnFactoryHelper.TryGetCode("1113803426371526"), Is.EqualTo("38"));
            Assert.That(SnFactoryHelper.TryGetCode("1114678626331619"), Is.EqualTo("46"));
        }

        [Test]
        public void TryGetCode_OtherOrShort_ReturnsNull()
        {
            Assert.That(SnFactoryHelper.TryGetCode("1119903426371526"), Is.Null);
            Assert.That(SnFactoryHelper.TryGetCode("1234"), Is.Null);
            Assert.That(SnFactoryHelper.TryGetCode(""), Is.Null);
            Assert.That(SnFactoryHelper.TryGetCode(null), Is.Null);
        }

        [Test]
        public void Matches_AllRecognized_Only38And46()
        {
            Assert.That(SnFactoryHelper.Matches("1113803426371526", SnFactoryFilter.AllRecognized), Is.True);
            Assert.That(SnFactoryHelper.Matches("1114678626331619", SnFactoryFilter.AllRecognized), Is.True);
            Assert.That(SnFactoryHelper.Matches("1119903426371526", SnFactoryFilter.AllRecognized), Is.False);
        }

        [Test]
        public void Matches_SpecificFactory()
        {
            Assert.That(SnFactoryHelper.Matches("1113803426371526", SnFactoryFilter.Fanster38), Is.True);
            Assert.That(SnFactoryHelper.Matches("1113803426371526", SnFactoryFilter.Huaxin46), Is.False);
            Assert.That(SnFactoryHelper.Matches("1114678626331619", SnFactoryFilter.Huaxin46), Is.True);
            Assert.That(SnFactoryHelper.Matches("1114678626331619", SnFactoryFilter.Fanster38), Is.False);
        }

        [Test]
        public void BuildSqlPredicate_ConsistentFragments()
        {
            Assert.That(
                SnFactoryHelper.BuildSqlPredicate("SN", SnFactoryFilter.AllRecognized),
                Is.EqualTo("LEN(SN) >= 5 AND SUBSTRING(SN, 4, 2) IN ('38','46')"));
            Assert.That(
                SnFactoryHelper.BuildSqlPredicate("e.SN", SnFactoryFilter.Fanster38),
                Is.EqualTo("LEN(e.SN) >= 5 AND SUBSTRING(e.SN, 4, 2) = '38'"));
            Assert.That(
                SnFactoryHelper.BuildSqlPredicate("SN", SnFactoryFilter.Huaxin46),
                Is.EqualTo("LEN(SN) >= 5 AND SUBSTRING(SN, 4, 2) = '46'"));
        }
    }
}
