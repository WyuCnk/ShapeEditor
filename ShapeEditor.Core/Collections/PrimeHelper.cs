namespace ShapeEditor.Core.Collections;

/// <summary>
/// 质数容量辅助类。
/// 
/// ULongHashSet / ULongLongMap 使用开放寻址哈希表。
/// 容量选质数通常能让线性探测分布更稳定。
/// </summary>
internal static class PrimeHelper
{
    private static readonly int[] Primes =
    [
        3, 7, 17, 37, 79, 163, 331, 673, 1361, 2729, 5471,
        10949, 21911, 43853, 87719, 175447, 350899, 701819,
        1403641, 2807303, 5614657, 11229331, 22458671, 44917381,
        89834777, 179669557, 359339171, 718678369, 1437356741
    ];

    public static int GetPrime(int min)
    {
        for (int i = 0; i < Primes.Length; i++)
        {
            if (Primes[i] >= min)
                return Primes[i];
        }

        // 超出预定义范围时，做简单奇数试探。
        // 实际搜索通常不会走到这里。
        for (int candidate = min | 1; candidate < int.MaxValue; candidate += 2)
        {
            if (IsPrime(candidate))
                return candidate;
        }

        return min;
    }

    private static bool IsPrime(int value)
    {
        if (value < 2)
            return false;

        if ((value & 1) == 0)
            return value == 2;

        int limit = (int)Math.Sqrt(value);

        for (int i = 3; i <= limit; i += 2)
        {
            if (value % i == 0)
                return false;
        }

        return true;
    }
}