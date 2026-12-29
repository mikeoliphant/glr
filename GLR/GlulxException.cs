namespace GLR
{
    /// <summary>A story file that can't be used, or an error in a running game.</summary>
    public class GlulxException : Exception
    {
        public GlulxException(string message)
            : base(message)
        {
        }

        public GlulxException(string message, uint address, Exception? inner = null)
            : base($"{message} (at 0x{address:X})", inner)
        {
            Address = address;
        }

        /// <summary>The address of the instruction that failed. Null if no game was running.</summary>
        public uint? Address { get; }
    }
}
