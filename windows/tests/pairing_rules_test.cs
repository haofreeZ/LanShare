using System;
using LanShare;

// 配对决策的自检：无框架、无 fixtures，直接 csc 编译后运行，失败返回非 0。
//   csc /nologo /out:%TEMP%\pairing_rules_test.exe PairRules.cs tests\pairing_rules_test.cs
static class PairingRulesTest
{
    static int _failed;
    static int _passed;

    static void Check(string what, bool ok)
    {
        if (ok) { _passed++; return; }
        _failed++;
        Console.WriteLine("FAIL  " + what);
    }

    static int Main()
    {
        // 1. 没有配对记录：一律新建 + 必须用户同意（哪怕请求方"猜对"了 token）
        var add = PairRules.Decide(false, null, "T0");
        Check("未配对 -> Add", add == PairAction.Add);
        Check("未配对 -> 需要同意", PairRules.NeedsConsent(add));
        Check("未配对 -> 不吃请求里的 token 当凭据", PairRules.NeedsConsent(PairRules.Decide(false, "T0", "T0")));

        // 2. 已有配对但没带旧 token：只能走用户确认，且不允许保留旧 token
        var noHeader = PairRules.Decide(true, "T0", null);
        Check("无 header -> Replace", noHeader == PairAction.Replace);
        Check("无 header -> 需要同意", PairRules.NeedsConsent(noHeader));
        Check("无 header -> 不保留 token", !PairRules.KeepsToken(noHeader));

        var emptyHeader = PairRules.Decide(true, "T0", "");
        Check("空 header -> Replace", emptyHeader == PairAction.Replace);
        Check("空 header -> 需要同意", PairRules.NeedsConsent(emptyHeader));

        // 3. 伪造/错误的 token 全部落回"必须同意"——这是修复前静默覆盖的入口
        foreach (var forged in new[] { "T_X", "T0x", "t0", "T", "T00", new string('T', 49) })
        {
            var a = PairRules.Decide(true, "T0", forged);
            Check("伪造 token [" + forged + "] -> 需要同意", PairRules.NeedsConsent(a));
            Check("伪造 token [" + forged + "] -> 不保留 token", !PairRules.KeepsToken(a));
        }

        // 4. 只有真正持有旧 token 才能免确认，且此时 token 保持不变
        var proof = PairRules.Decide(true, "T0", "T0");
        Check("持有旧 token -> UpdateAddress", proof == PairAction.UpdateAddress);
        Check("持有旧 token -> 免确认", !PairRules.NeedsConsent(proof));
        Check("持有旧 token -> 保留 token", PairRules.KeepsToken(proof));
        Check("持有旧 token -> 只改地址", proof != PairAction.Replace && proof != PairAction.Add);

        // 5. token 比较的边界
        Check("空 vs 空 不算证明", !PairRules.TokenEquals("", ""));
        Check("null vs 空 不算证明", !PairRules.TokenEquals(null, ""));
        Check("空 vs 有值 不算证明", !PairRules.TokenEquals("", "T0"));
        Check("长度不同 不算证明", !PairRules.TokenEquals("T0", "T0T0"));
        Check("大小写敏感", !PairRules.TokenEquals("T0", "t0"));
        Check("完全相同 才算证明", PairRules.TokenEquals("T0", "T0"));

        // 6. 核心安全属性：任何"不知道旧 token"的请求都不可能免确认地改配对表
        foreach (var stored in new[] { "T0", "0123456789abcdef0123456789abcdef0123456789abcdef" })
        foreach (var forged in new[] { null, "", "x", stored + "x", stored.Substring(0, stored.Length - 1), stored.ToUpperInvariant() })
        {
            // token 比较大小写敏感，所以这里只有完全相等才跳过（用值比较，别用引用比较）
            if (forged != null && string.Equals(forged, stored, StringComparison.Ordinal)) continue;
            var a = PairRules.Decide(true, stored, forged);
            Check("不知道旧 token 就不能免确认", PairRules.NeedsConsent(a) && !PairRules.KeepsToken(a));
        }

        // 7. 广播能不能改写已配对地址——这是「不把 token 发给陌生人」的关键
        //    没有认证过的地址：一律不改
        Check("无认证记录 + 陌生地址 -> 不改",
            !PairRules.AcceptAddressFromBroadcast("192.168.1.5", null, "192.168.1.99"));
        Check("无认证记录 + 陌生地址(空认证) -> 不改",
            !PairRules.AcceptAddressFromBroadcast("192.168.1.5", "", "192.168.1.99"));
        //    地址没变（只是端口变了）：接受，这样才能跟上对方端口变化
        Check("同地址改端口 -> 接受",
            PairRules.AcceptAddressFromBroadcast("192.168.1.5", null, "192.168.1.5"));
        Check("同地址改端口(有认证) -> 接受",
            PairRules.AcceptAddressFromBroadcast("192.168.1.5", "192.168.1.5", "192.168.1.5"));
        //    地址变了，但这个新地址是对端带 token 连进来时的源地址：接受（DHCP 换 IP 自愈）
        Check("认证过的新地址 -> 接受",
            PairRules.AcceptAddressFromBroadcast("192.168.1.5", "192.168.1.7", "192.168.1.7"));
        Check("认证过的新地址(大小写无关) -> 接受",
            PairRules.AcceptAddressFromBroadcast("192.168.1.5", "FD00::1", "fd00::1"));
        //    地址变了且没认证过：拒绝（攻击者冒充对端 id 广播的情况）
        Check("未认证的新地址 -> 拒绝",
            !PairRules.AcceptAddressFromBroadcast("192.168.1.5", "192.168.1.7", "192.168.1.9"));
        Check("认证过 A 却声称 B -> 拒绝",
            !PairRules.AcceptAddressFromBroadcast("192.168.1.5", "192.168.1.7", "192.168.1.8"));
        Check("空地址 -> 拒绝", !PairRules.AcceptAddressFromBroadcast("192.168.1.5", null, null));
        Check("空地址(认证过) -> 拒绝", !PairRules.AcceptAddressFromBroadcast("192.168.1.5", "192.168.1.5", ""));
        //    记录里没有 host（畸形/历史数据）时，只要地址被认证过仍可接受
        Check("无记录 host + 认证过的地址 -> 接受",
            PairRules.AcceptAddressFromBroadcast(null, "192.168.1.7", "192.168.1.7"));
        Check("无记录 host + 未认证地址 -> 拒绝",
            !PairRules.AcceptAddressFromBroadcast(null, null, "192.168.1.7"));

        Console.WriteLine(_failed == 0
            ? "PASS  " + _passed + "/" + _passed + " 项"
            : "FAILED  " + _failed + " 项失败，" + _passed + " 项通过");
        return _failed == 0 ? 0 : 1;
    }
}
