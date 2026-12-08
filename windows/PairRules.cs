using System;

namespace LanShare
{
    public enum PairAction
    {
        /// 没有配对记录：新建，必须用户点同意
        Add,
        /// 有配对记录但没有旧凭据：重建（换 token），必须用户点同意
        Replace,
        /// 有配对记录且请求方持有旧 token：只更新地址/端口，token 不变，免确认
        UpdateAddress
    }

    /// <summary>
    /// 配对决策：把「什么时候允许改配对表」收敛到一个地方。
    /// 规则只有一条——token 只能由「用户点同意」来建立或替换；
    /// 没带对旧 token 的请求，无论什么理由都只能走用户确认。
    /// </summary>
    public static class PairRules
    {
        public static PairAction Decide(bool hasExisting, string storedToken, string headerToken)
        {
            if (!hasExisting) return PairAction.Add;
            return TokenEquals(storedToken, headerToken) ? PairAction.UpdateAddress : PairAction.Replace;
        }

        /// 只有「持有旧 token 更新地址」不需要用户确认，其余一律要弹窗同意
        public static bool NeedsConsent(PairAction action)
        {
            return action != PairAction.UpdateAddress;
        }

        /// 只有免确认的动作才保留旧 token（换 token 必然伴随一次用户同意）
        public static bool KeepsToken(PairAction action)
        {
            return action == PairAction.UpdateAddress;
        }

        /// 定长比较，避免按长度/前缀提前返回
        public static bool TokenEquals(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            if (a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        /// <summary>
        /// 广播能不能改写已配对地址。广播是无鉴权的、且 id 和地址都由发送方随便填，
        /// 所以只接受两种情况：
        ///   1) 广播里的地址就是现在记录里的地址（只允许它改端口）；
        ///   2) 这个地址是对端用正确 token 主动连进来时的源地址（TCP 源地址伪造不了）。
        /// 绝不为了「验证」把 token 发给广播方——那等于把凭据直接送出去。
        /// </summary>
        public static bool AcceptAddressFromBroadcast(string storedHost, string lastAuthIp, string claimedHost)
        {
            if (string.IsNullOrEmpty(claimedHost)) return false;
            if (string.Equals(claimedHost, storedHost, StringComparison.OrdinalIgnoreCase)) return true;
            return !string.IsNullOrEmpty(lastAuthIp)
                && string.Equals(claimedHost, lastAuthIp, StringComparison.OrdinalIgnoreCase);
        }
    }
}
