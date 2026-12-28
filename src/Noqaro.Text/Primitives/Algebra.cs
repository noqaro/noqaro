using System.Runtime.CompilerServices;

namespace Noqaro.Text;

public interface IMonoid<TSelf>
    where TSelf : struct, IMonoid<TSelf>
{
    static abstract TSelf Identity { get; }
    static abstract TSelf Combine(in TSelf left, in TSelf right);
}

public interface ISummarizable<TSummary>
    where TSummary : struct, IMonoid<TSummary>
{
    TSummary Summary { get; }
}

public interface ICoalescable<TSelf>
{
    static abstract bool TryMerge(in TSelf left, in TSelf right, out TSelf merged);
}

public interface IDimension<TSummary, TMeasure>
    where TSummary : struct, IMonoid<TSummary>
    where TMeasure : struct, IMonoid<TMeasure>, IComparable<TMeasure>
{
    static abstract TMeasure Project(in TSummary summary);
}

public readonly record struct RollingHash(ulong Value, ulong Power) : IMonoid<RollingHash>
{
    private const ulong Modulus = (1UL << 61) - 1UL;
    private const ulong Base = 263UL;
    private const ulong Base2 = (Base * Base) % Modulus;
    private const ulong Base3 = (Base2 * Base) % Modulus;
    private const ulong Base4 = (Base2 * Base2) % Modulus;

    public static RollingHash Identity => new(0UL, 1UL);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RollingHash Combine(in RollingHash left, in RollingHash right)
    {
        if (left.Power == 1UL && left.Value == 0UL)
            return right;
        if (right.Power == 1UL && right.Value == 0UL)
            return left;

        ulong shifted = MulMod(left.Value, right.Power);
        ulong combined = AddMod(shifted, right.Value);
        ulong power = MulMod(left.Power, right.Power);
        return new RollingHash(combined, power);
    }

    public static unsafe RollingHash Compute(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
            return Identity;

        ulong hash = 0UL;
        ulong power = 1UL;
        int len = bytes.Length;
        int i = 0;

        fixed (byte* ptr = bytes)
        {
            while (i + 4 <= len)
            {
                ulong b0 = ptr[i] + 1UL;
                ulong b1 = ptr[i + 1] + 1UL;
                ulong b2 = ptr[i + 2] + 1UL;
                ulong b3 = ptr[i + 3] + 1UL;

                ulong block = b0 * Base3 + b1 * Base2 + b2 * Base + b3;
                if (block >= Modulus)
                    block %= Modulus;

                hash = AddMod(MulMod(hash, Base4), block);
                power = MulMod(power, Base4);
                i += 4;
            }

            while (i < len)
            {
                hash = AddMod(MulMod(hash, Base), ptr[i] + 1UL);
                power = MulMod(power, Base);
                i++;
            }
        }

        return new RollingHash(hash, power);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong MulMod(ulong a, ulong b)
    {
        UInt128 prod = (UInt128)a * b;
        ulong lo = (ulong)prod & Modulus;
        ulong hi = (ulong)(prod >> 61);
        return AddMod(lo, hi);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong AddMod(ulong a, ulong b)
    {
        ulong sum = a + b;
        return sum >= Modulus ? sum - Modulus : sum;
    }
}
