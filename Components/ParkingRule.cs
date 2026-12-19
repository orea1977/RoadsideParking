using System;
using Colossal.Serialization.Entities;
using Unity.Entities;

namespace RoadsideParking.Components
{
    [Flags]
    public enum ParkingRuleFlags : byte
    {
        None = 0,
        BanLeft = 1 << 0,
        BanRight = 1 << 1,
        BanBoth = BanLeft | BanRight,

        /// <summary>
        /// The side uses dynamic pricing: DynamicPricingSystem adjusts the fee by occupancy and stores the current value in m_FeeLeft / m_FeeRight.
        /// Older versions of the mod ignore these bits and treat the fee as fixed, so the save format version stays the same.
        /// </summary>
        DynamicLeft = 1 << 2,
        DynamicRight = 1 << 3,
        DynamicBoth = DynamicLeft | DynamicRight,
    }

    /// <summary>
    /// Parking rule attached to a road edge.
    /// Left and right match the game's ParkingLaneFlags.RightSide (relative to the edge direction).
    /// </summary>
    public struct ParkingRule : IComponentData, ISerializable
    {
        /// <summary>A fee with this value means "use the game's own fee" (the district policy).</summary>
        public const ushort kUseDefaultFee = ushort.MaxValue;

        private const byte kVersion = 1;

        public ParkingRuleFlags m_Flags;
        public ushort m_FeeLeft;
        public ushort m_FeeRight;

        /// <summary>
        /// A rule with no customization. Note that default(ParkingRule) has a fee of 0 (free),
        /// not the game's own fee, so always start new rules from here.
        /// </summary>
        public static ParkingRule Default => new ParkingRule
        {
            m_Flags = ParkingRuleFlags.None,
            m_FeeLeft = kUseDefaultFee,
            m_FeeRight = kUseDefaultFee,
        };

        public bool IsDefault =>
            m_Flags == ParkingRuleFlags.None &&
            m_FeeLeft == kUseDefaultFee &&
            m_FeeRight == kUseDefaultFee;

        public bool IsBanned(bool rightSide) =>
            (m_Flags & (rightSide ? ParkingRuleFlags.BanRight : ParkingRuleFlags.BanLeft)) != 0;

        public ushort GetFee(bool rightSide) => rightSide ? m_FeeRight : m_FeeLeft;

        public bool IsDynamic(bool rightSide) =>
            (m_Flags & (rightSide ? ParkingRuleFlags.DynamicRight : ParkingRuleFlags.DynamicLeft)) != 0;

        public void SetBanned(bool rightSide, bool banned)
        {
            ParkingRuleFlags flag = rightSide ? ParkingRuleFlags.BanRight : ParkingRuleFlags.BanLeft;
            m_Flags = banned ? m_Flags | flag : m_Flags & ~flag;
        }

        public void SetDynamic(bool rightSide, bool dynamic)
        {
            ParkingRuleFlags flag = rightSide ? ParkingRuleFlags.DynamicRight : ParkingRuleFlags.DynamicLeft;
            m_Flags = dynamic ? m_Flags | flag : m_Flags & ~flag;
        }

        public void SetFee(bool rightSide, ushort fee)
        {
            if (rightSide)
                m_FeeRight = fee;
            else
                m_FeeLeft = fee;
        }

        /// <summary>Swaps left and right (used when a segment runs opposite to its source segment).</summary>
        public ParkingRule Swapped()
        {
            var result = new ParkingRule { m_FeeLeft = m_FeeRight, m_FeeRight = m_FeeLeft };
            result.SetBanned(false, IsBanned(true));
            result.SetBanned(true, IsBanned(false));
            result.SetDynamic(false, IsDynamic(true));
            result.SetDynamic(true, IsDynamic(false));
            return result;
        }

        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
        {
            writer.Write(kVersion);
            writer.Write((byte)m_Flags);
            writer.Write(m_FeeLeft);
            writer.Write(m_FeeRight);
        }

        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        {
            reader.Read(out byte version);
            reader.Read(out byte flags);
            m_Flags = (ParkingRuleFlags)flags;
            reader.Read(out m_FeeLeft);
            reader.Read(out m_FeeRight);
            // If the format changes later, branch on version to read older saves
        }
    }
}
