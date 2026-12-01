namespace Vertex
{
    /// <summary>
    /// Everyday maths on floats, named as in Unity's <c>Mathf</c> so scripts written for it carry over: clamps, lerps,
    /// angles in degrees, smoothing, rounding to ints. Angles here are in degrees unless the name says otherwise.
    /// </summary>
    public static class Mathf
    {
        public const float PI = MathF.PI;
        public const float Infinity = float.PositiveInfinity;
        public const float NegativeInfinity = float.NegativeInfinity;

        /// <summary>The smallest float above 0.</summary>
        public const float Epsilon = float.Epsilon;

        /// <summary>Multiply degrees by this for radians.</summary>
        public const float Deg2Rad = MathF.PI / 180f;

        /// <summary>Multiply radians by this for degrees.</summary>
        public const float Rad2Deg = 180f / MathF.PI;

        public static float Abs(float f) => MathF.Abs(f);
        public static int Abs(int value) => Math.Abs(value);
        public static float Sqrt(float f) => MathF.Sqrt(f);
        public static float Pow(float f, float p) => MathF.Pow(f, p);
        public static float Exp(float power) => MathF.Exp(power);
        public static float Log(float f) => MathF.Log(f);
        public static float Log(float f, float p) => MathF.Log(f, p);
        public static float Log10(float f) => MathF.Log10(f);

        public static float Sin(float radians) => MathF.Sin(radians);
        public static float Cos(float radians) => MathF.Cos(radians);
        public static float Tan(float radians) => MathF.Tan(radians);
        public static float Asin(float f) => MathF.Asin(f);
        public static float Acos(float f) => MathF.Acos(f);
        public static float Atan(float f) => MathF.Atan(f);
        public static float Atan2(float y, float x) => MathF.Atan2(y, x);

        public static float Min(float a, float b) => MathF.Min(a, b);
        public static float Max(float a, float b) => MathF.Max(a, b);
        public static int Min(int a, int b) => Math.Min(a, b);
        public static int Max(int a, int b) => Math.Max(a, b);
        public static float Min(params float[] values) => values.Length == 0 ? 0f : values.Min();
        public static float Max(params float[] values) => values.Length == 0 ? 0f : values.Max();
        public static int Min(params int[] values) => values.Length == 0 ? 0 : values.Min();
        public static int Max(params int[] values) => values.Length == 0 ? 0 : values.Max();

        /// <summary>1 for 0 and above, -1 below (as Unity has it; <see cref="MathF.Sign(float)"/> gives 0 for 0).</summary>
        public static float Sign(float f) => f >= 0f ? 1f : -1f;

        public static float Floor(float f) => MathF.Floor(f);
        public static float Ceil(float f) => MathF.Ceiling(f);

        /// <summary>Rounded to the nearest whole number, halves to the even one (as Unity does).</summary>
        public static float Round(float f) => MathF.Round(f);
        public static int FloorToInt(float f) => (int)MathF.Floor(f);
        public static int CeilToInt(float f) => (int)MathF.Ceiling(f);
        public static int RoundToInt(float f) => (int)MathF.Round(f);

        /// <summary><paramref name="value"/> kept between <paramref name="min"/> and <paramref name="max"/>.</summary>
        public static float Clamp(float value, float min, float max) => value < min ? min : value > max ? max : value;
        public static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;

        /// <summary><paramref name="value"/> kept between 0 and 1.</summary>
        public static float Clamp01(float value) => Clamp(value, 0f, 1f);

        /// <summary>From <paramref name="a"/> to <paramref name="b"/> by <paramref name="t"/>, which is kept between 0 and 1.</summary>
        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);

        /// <summary>From <paramref name="a"/> to <paramref name="b"/> by <paramref name="t"/>, going past either end if it's outside 0 to 1.</summary>
        public static float LerpUnclamped(float a, float b, float t) => a + (b - a) * t;

        /// <summary>How far <paramref name="value"/> is from <paramref name="a"/> to <paramref name="b"/>, from 0 to 1. 0 if they're the same.</summary>
        public static float InverseLerp(float a, float b, float value) => a == b ? 0f : Clamp01((value - a) / (b - a));

        /// <summary>Between two angles by <paramref name="t"/> (0 to 1), the short way round.</summary>
        public static float LerpAngle(float a, float b, float t) => a + DeltaAngle(a, b) * Clamp01(t);

        /// <summary><paramref name="current"/> moved towards <paramref name="target"/> by at most <paramref name="maxDelta"/>, without passing it.</summary>
        public static float MoveTowards(float current, float target, float maxDelta) =>
            MathF.Abs(target - current) <= maxDelta ? target : current + MathF.Sign(target - current) * maxDelta;

        /// <summary>As <see cref="MoveTowards"/>, for angles, the short way round.</summary>
        public static float MoveTowardsAngle(float current, float target, float maxDelta)
        {
            float delta = DeltaAngle(current, target);
            return -maxDelta < delta && delta < maxDelta ? target : MoveTowards(current, current + delta, maxDelta);
        }

        /// <summary>The shortest turn from angle <paramref name="current"/> to angle <paramref name="target"/>: -180 to 180.</summary>
        public static float DeltaAngle(float current, float target)
        {
            float delta = Repeat(target - current, 360f);
            return delta > 180f ? delta - 360f : delta;
        }

        /// <summary><paramref name="t"/> wrapped round to between 0 and <paramref name="length"/>.</summary>
        public static float Repeat(float t, float length) => Clamp(t - MathF.Floor(t / length) * length, 0f, length);

        /// <summary><paramref name="t"/> going back and forth between 0 and <paramref name="length"/>.</summary>
        public static float PingPong(float t, float length)
        {
            t = Repeat(t, length * 2f);
            return length - MathF.Abs(t - length);
        }

        /// <summary>From <paramref name="from"/> to <paramref name="to"/> by <paramref name="t"/>, easing in and out.</summary>
        public static float SmoothStep(float from, float to, float t)
        {
            t = Clamp01(t);
            t = t * t * (3f - 2f * t);
            return from + (to - from) * t;
        }

        /// <summary>Whether two floats are as good as equal, allowing for rounding.</summary>
        public static bool Approximately(float a, float b) =>
            MathF.Abs(b - a) < MathF.Max(1e-6f * MathF.Max(MathF.Abs(a), MathF.Abs(b)), float.Epsilon * 8f);

        /// <summary>
        /// Eases <paramref name="current"/> towards <paramref name="target"/> like a damped spring, taking about
        /// <paramref name="smoothTime"/> seconds, without overshooting. Keep <paramref name="velocity"/> between calls.
        /// <paramref name="deltaTime"/> is <see cref="Time.DeltaTime"/> if not given.
        /// </summary>
        public static float SmoothDamp(float current, float target, ref float velocity, float smoothTime, float maxSpeed = float.PositiveInfinity, float deltaTime = -1f)
        {
            if (deltaTime < 0f) deltaTime = Time.DeltaTime;
            smoothTime = MathF.Max(0.0001f, smoothTime);
            float omega = 2f / smoothTime;
            float x = omega * deltaTime;
            float exp = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);

            float change = current - target;
            float wanted = target;
            float maxChange = maxSpeed * smoothTime;
            change = Clamp(change, -maxChange, maxChange);
            target = current - change;

            float temp = (velocity + omega * change) * deltaTime;
            velocity = (velocity - omega * temp) * exp;
            float result = target + (change + temp) * exp;

            // Don't overshoot.
            if (wanted - current > 0f == result > wanted)
            {
                result = wanted;
                velocity = deltaTime > 0f ? (result - wanted) / deltaTime : 0f;
            }

            return result;
        }

        /// <summary>As <see cref="SmoothDamp"/>, for angles, the short way round.</summary>
        public static float SmoothDampAngle(float current, float target, ref float velocity, float smoothTime, float maxSpeed = float.PositiveInfinity, float deltaTime = -1f) =>
            SmoothDamp(current, current + DeltaAngle(current, target), ref velocity, smoothTime, maxSpeed, deltaTime);

        public static bool IsPowerOfTwo(int value) => value > 0 && (value & (value - 1)) == 0;

        /// <summary>The smallest power of two at or above <paramref name="value"/>.</summary>
        public static int NextPowerOfTwo(int value) => value <= 1 ? 1 : (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)value);

        /// <summary>The power of two nearest <paramref name="value"/>.</summary>
        public static int ClosestPowerOfTwo(int value)
        {
            int up = NextPowerOfTwo(value), down = up >> 1;
            return down > 0 && value - down < up - value ? down : up;
        }

        /// <summary>
        /// Smooth noise at a point on a plane, from 0 to 1 (Perlin's), the same for the same point every time. Steps of
        /// about 1 go from one bump to the next; scale the point to make them bigger or smaller.
        /// </summary>
        public static float PerlinNoise(float x, float y)
        {
            int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
            float xf = x - xi, yf = y - yi;
            float u = Fade(xf), v = Fade(yf);
            float a = Corner(xi, yi, xf, yf), b = Corner(xi + 1, yi, xf - 1f, yf);
            float c = Corner(xi, yi + 1, xf, yf - 1f), d = Corner(xi + 1, yi + 1, xf - 1f, yf - 1f);
            float value = LerpUnclamped(LerpUnclamped(a, b, u), LerpUnclamped(c, d, u), v);
            return Clamp01(value * 0.70710677f + 0.5f);

            static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);

            // A gradient from a hash of the corner, dotted with the way to the point.
            static float Corner(int cx, int cy, float dx, float dy)
            {
                uint hash = (uint)cx * 0x8DA6B343u ^ (uint)cy * 0xD8163841u;
                hash ^= hash >> 13;
                hash *= 0x85EBCA6Bu;
                hash ^= hash >> 16;
                return (hash & 7) switch
                {
                    0 => dx + dy,
                    1 => dx - dy,
                    2 => -dx + dy,
                    3 => -dx - dy,
                    4 => dx * 1.4142135f,
                    5 => -dx * 1.4142135f,
                    6 => dy * 1.4142135f,
                    _ => -dy * 1.4142135f
                };
            }
        }
    }
}
