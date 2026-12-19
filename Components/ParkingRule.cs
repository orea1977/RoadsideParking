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
        /// 該側採動態收費：費率由 DynamicPricingSystem 依佔用率調整，目前值存在 m_FeeLeft / m_FeeRight。
        /// 舊版 mod 讀到這兩個位元會忽略，把費率當固定費率使用，所以存檔格式不必升版。
        /// </summary>
        DynamicLeft = 1 << 2,
        DynamicRight = 1 << 3,
        DynamicBoth = DynamicLeft | DynamicRight,
    }

    /// <summary>
    /// 掛在道路 edge 上的停車規則。
    /// 左右側的定義與原版 ParkingLaneFlags.RightSide 一致（相對於 edge 的方向）。
    /// </summary>
    public struct ParkingRule : IComponentData, ISerializable
    {
        /// <summary>費率為此值時代表沿用原版（行政區政策）的計算結果。</summary>
        public const ushort kUseDefaultFee = ushort.MaxValue;

        private const byte kVersion = 1;

        public ParkingRuleFlags m_Flags;
        public ushort m_FeeLeft;
        public ushort m_FeeRight;

        /// <summary>
        /// 「沒有任何自訂」的規則。注意 default(ParkingRule) 的費率是 0（免費），
        /// 不是沿用原版，所以建立新規則時請從這裡開始。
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

        /// <summary>左右對調（路段方向與來源路段相反時使用）。</summary>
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
            // 之後格式有變動時，依 version 分支處理舊存檔
        }
    }
}
