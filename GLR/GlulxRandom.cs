using System.Numerics;

namespace GLR
{
    /// <summary>
    /// The random numbers of a machine: xoshiro128**, by David Blackman and Sebastiano Vigna (public domain,
    /// https://prng.di.unimi.it/xoshiro128starstar.c). Our own, so that the same seed gives the same game everywhere.
    /// </summary>
    internal class GlulxRandom
    {
        private uint a;
        private uint b;
        private uint c;
        private uint d;

        public GlulxRandom()
        {
            Seed(0);
        }

        /// <summary>Starts a sequence that is always the same for a seed, or for zero, one that can't be predicted.</summary>
        public void Seed(uint seed)
        {
            ulong state = seed == 0 ? (ulong)Random.Shared.NextInt64() : seed;

            a = Mix(ref state);
            b = Mix(ref state);
            c = Mix(ref state);
            d = Mix(ref state) | 1;
        }

        public void CopyFrom(GlulxRandom other)
        {
            a = other.a;
            b = other.b;
            c = other.c;
            d = other.d;
        }

        /// <summary>All there is to it, to go on with the same numbers.</summary>
        public uint[] State
        {
            get => [a, b, c, d];
            set => (a, b, c, d) = (value[0], value[1], value[2], value[3]);
        }

        public uint Next()
        {
            uint result = BitOperations.RotateLeft(b * 5, 7) * 9;
            uint shifted = b << 9;

            c ^= a;
            d ^= b;
            b ^= c;
            a ^= d;
            c ^= shifted;
            d = BitOperations.RotateLeft(d, 11);

            return result;
        }

        // splitmix64, which its authors recommend to seed it with
        private static uint Mix(ref ulong state)
        {
            state += 0x9E3779B97F4A7C15;

            ulong z = state;

            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EB;

            return (uint)((z ^ (z >> 31)) >> 32);
        }
    }
}
