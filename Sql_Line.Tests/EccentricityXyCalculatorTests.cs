using System;
using System.Linq;

using NUnit.Framework;

using Sql_Line.Helpers;



namespace Sql_Line.Tests

{

    [TestFixture]

    public class EccentricityXyCalculatorTests

    {

        [Test]

        public void TryCompute_NullOrWrongLength_ReturnsFalse()

        {

            Assert.That(EccentricityXyCalculator.TryCompute(null, out _, out _), Is.False);

            Assert.That(EccentricityXyCalculator.TryCompute(new decimal[11], out _, out _), Is.False);

        }



        [Test]

        public void TryCompute_AllZero_ReturnsZero()

        {

            var pts = new decimal[12];

            Assert.That(EccentricityXyCalculator.TryCompute(pts, out var x, out var y), Is.True);

            Assert.That(x, Is.EqualTo(0).Within(1e-12));

            Assert.That(y, Is.EqualTo(0).Within(1e-12));

        }



        [Test]

        public void TryCompute_OnlyE1Positive_PointsToward120Deg()

        {

            // P1=3, P7=0 → E1=3，向量指向 θ=120°

            var pts = new decimal[12];

            pts[0] = 3m;

            pts[6] = 0m;



            Assert.That(EccentricityXyCalculator.TryCompute(pts, out var x, out var y), Is.True);



            Assert.That(x, Is.EqualTo(-0.5).Within(1e-12));

            Assert.That(y, Is.EqualTo(Math.Sqrt(3) / 2).Within(1e-12));



            var angleDeg = Math.Atan2(y, x) * 180.0 / Math.PI;

            if (angleDeg < 0) angleDeg += 360;

            Assert.That(angleDeg, Is.EqualTo(120).Within(1e-6));

        }



        [Test]

        public void TryCompute_EqualsLegacySixPair()

        {

            var rng = new Random(20260828);

            var pts = new decimal[12];

            for (var i = 0; i < 12; i++)

            {

                pts[i] = (decimal)(rng.NextDouble() * 0.4 - 0.2);

            }



            Assert.That(EccentricityXyCalculator.TryCompute(pts, out var x, out var y), Is.True);



            double sumX = 0, sumY = 0;

            for (var i = 0; i < 6; i++)

            {

                var ei = (double)(pts[i] - pts[i + 6]);

                var rad = EccentricityXyCalculator.ThetaDegrees[i] * Math.PI / 180.0;

                sumX += ei * Math.Cos(rad);

                sumY += ei * Math.Sin(rad);

            }



            Assert.That(x, Is.EqualTo(sumX / 3.0).Within(1e-12));

            Assert.That(y, Is.EqualTo(sumY / 3.0).Within(1e-12));

        }



        [Test]

        public void TryCompute_UsesSignedDiff_NotAbs()

        {

            // P1=1, P7=4 → E1=-3

            var pts = new decimal[12];

            pts[0] = 1m;

            pts[6] = 4m;



            Assert.That(EccentricityXyCalculator.TryCompute(pts, out var x, out var y), Is.True);



            var e1 = 1.0 - 4.0;

            var expectedX = (1.0 / 3.0) * (e1 * Math.Cos(120 * Math.PI / 180));

            var expectedY = (1.0 / 3.0) * (e1 * Math.Sin(120 * Math.PI / 180));

            Assert.That(x, Is.EqualTo(expectedX).Within(1e-12));

            Assert.That(y, Is.EqualTo(expectedY).Within(1e-12));



            var angleDeg = Math.Atan2(y, x) * 180.0 / Math.PI;

            if (angleDeg < 0) angleDeg += 360;

            Assert.That(angleDeg, Is.EqualTo(300).Within(1e-6));

        }



        [Test]

        public void TryCompute_PureFirstHarmonic_RecoversScaleTwo()

        {

            var pts = new decimal[12];

            for (var k = 0; k < 12; k++)

            {

                var rad = EccentricityXyCalculator.ThetaDegrees12[k] * Math.PI / 180.0;

                pts[k] = (decimal)Math.Cos(rad);

            }



            Assert.That(EccentricityXyCalculator.TryCompute(pts, out var x, out var y), Is.True);

            Assert.That(x, Is.EqualTo(2.0).Within(1e-9));

            Assert.That(y, Is.EqualTo(0.0).Within(1e-9));

        }



        [Test]

        public void TryCompute_DcOffsetDoesNotAffectXy()

        {

            var pts = new decimal[12];

            for (var k = 0; k < 12; k++)

            {

                var rad = EccentricityXyCalculator.ThetaDegrees12[k] * Math.PI / 180.0;

                pts[k] = (decimal)(5.0 + Math.Sin(rad));

            }



            Assert.That(EccentricityXyCalculator.TryCompute(pts, out var x, out var y), Is.True);

            Assert.That(x, Is.EqualTo(0.0).Within(1e-9));

            Assert.That(y, Is.EqualTo(2.0).Within(1e-9));

        }



        [Test]

        public void TryComputeDecimal_RoundsToEightPlacesAwayFromZero()

        {

            var pts = new decimal[12];

            pts[0] = 3m;

            Assert.That(EccentricityXyCalculator.TryComputeDecimal(pts, out var dx, out var dy), Is.True);

            Assert.That(dx.HasValue, Is.True);

            Assert.That(dy.HasValue, Is.True);

            Assert.That(dx.Value, Is.EqualTo(-0.50000000m));

            Assert.That(dy.Value, Is.EqualTo(EccentricityXyCalculator.RoundStored(Math.Sqrt(3) / 2)));

        }

        [Test]
        public void TryComputeDecimal_WithDiameter_ReturnsOffsetDiameter()
        {
            var pts = new decimal[12];
            pts[0] = 3m;

            Assert.That(
                EccentricityXyCalculator.TryComputeDecimal(pts, out var dx, out var dy, out var dd),
                Is.True);
            Assert.That(dd, Is.EqualTo(2.00000000m));
        }

        [Test]
        public void ComputeOffsetDiameter_ReturnsNullWhenXyMissing()
        {
            Assert.That(EccentricityXyCalculator.ComputeOffsetDiameter(null, 1m), Is.Null);
            Assert.That(EccentricityXyCalculator.ComputeOffsetDiameter(1m, null), Is.Null);
        }

        [Test]
        public void ComputeOffsetDiameter_MatchesPythagoreanFormula()
        {
            var d = EccentricityXyCalculator.ComputeOffsetDiameter(-0.5m, 0.86602540m);
            Assert.That(d, Is.EqualTo(2.00000000m));
        }

        [Test]
        public void TryComputeFromSlots_AllNull_ReturnsFalse()
        {
            var slots = new decimal?[12];
            Assert.That(EccentricityXyCalculator.TryComputeFromSlots(slots, out var x, out var y), Is.False);
            Assert.That(x, Is.Null);
            Assert.That(y, Is.Null);
        }

        [Test]
        public void TryComputeFromSlots_AllPresent_MatchesTryCompute()
        {
            var pts = new decimal[12];
            pts[0] = 3m;
            var slots = new decimal?[12];
            for (var i = 0; i < 12; i++)
            {
                slots[i] = pts[i];
            }

            Assert.That(EccentricityXyCalculator.TryComputeFromSlots(slots, out var dx, out var dy), Is.True);
            Assert.That(EccentricityXyCalculator.TryComputeDecimal(pts, out var expectedX, out var expectedY), Is.True);
            Assert.That(dx, Is.EqualTo(expectedX));
            Assert.That(dy, Is.EqualTo(expectedY));
        }

        [Test]
        public void TryComputeMesFromRaw_Diff1And7_MapToPoint2And8()
        {
            var mes = new decimal?[12];
            mes[0] = 1m;  // difference1 → PLC point 2
            mes[6] = 7m;  // difference7 → PLC point 8

            Assert.That(EccentricityXyCalculator.TryComputeMesFromRaw(mes, out var x, out var y), Is.False);

            for (var i = 0; i < 12; i++)
            {
                if (i != 0 && i != 6)
                {
                    mes[i] = 0m;
                }
            }

            Assert.That(EccentricityXyCalculator.TryComputeMesFromRaw(mes, out x, out y), Is.True);
            Assert.That(x.HasValue, Is.True);
            Assert.That(y.HasValue, Is.True);
        }

        [Test]
        public void TryComputeMesFromRaw_UsesAbsBeforeCompute()
        {
            var mes = new decimal?[12];
            for (var i = 0; i < 12; i++)
            {
                mes[i] = 0m;
            }

            mes[1] = -2m; // difference2 → PLC point 1
            mes[7] = 0m;  // difference8 → PLC point 7

            Assert.That(EccentricityXyCalculator.TryComputeMesFromRaw(mes, out var mesX, out var mesY), Is.True);

            var plc = new decimal?[12];
            for (var i = 0; i < 12; i++)
            {
                plc[i] = 0m;
            }

            plc[0] = 2m;
            plc[6] = 0m;

            EccentricityXyCalculator.TryComputeFromSlots(plc, out var plcX, out var plcY);
            Assert.That(mesX, Is.EqualTo(plcX));
            Assert.That(mesY, Is.EqualTo(plcY));
        }

        [Test]
        public void FormatLegend_TrimsTrailingZeros()
        {
            Assert.That(EccentricityXyCalculator.FormatLegend(0.50000000m), Is.EqualTo("0.5"));
            Assert.That(EccentricityXyCalculator.FormatLegend(-0.86602540m), Is.EqualTo("-0.866"));
        }

        [Test]
        public void FormatTooltip_KeepsSixDecimals()
        {
            Assert.That(EccentricityXyCalculator.FormatTooltip(0.5m), Is.EqualTo("0.5"));
            Assert.That(EccentricityXyCalculator.FormatTooltip(-0.5000001m), Is.EqualTo("-0.5"));
        }

        [Test]
        public void FormatExport_UsesEightDecimalPlaces()
        {
            Assert.That(EccentricityXyCalculator.FormatExport(-0.50000000m), Is.EqualTo("-0.50000000"));
        }

    }

}


