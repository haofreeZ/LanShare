package com.lanshare.app;

// 配对决策的自检：不依赖 Android SDK，javac/java 直接跑，失败返回非 0。
// 用例与 windows\tests\pairing_rules_test.cs 完全对应，保证两端行为一致。
public class PairRulesTest {

    static int failed;
    static int passed;

    static void check(String what, boolean ok) {
        if (ok) { passed++; return; }
        failed++;
        System.out.println("FAIL  " + what);
    }

    public static void main(String[] args) {
        // 1. 没有配对记录：一律新建 + 必须用户同意
        PairRules.Action add = PairRules.decide(false, null, "T0");
        check("未配对 -> ADD", add == PairRules.Action.ADD);
        check("未配对 -> 需要同意", PairRules.needsConsent(add));
        check("未配对 -> 不吃请求里的 token 当凭据",
                PairRules.needsConsent(PairRules.decide(false, "T0", "T0")));

        // 2. 已有配对但没带旧 token：只能走用户确认，且不保留旧 token
        PairRules.Action noHeader = PairRules.decide(true, "T0", null);
        check("无 header -> REPLACE", noHeader == PairRules.Action.REPLACE);
        check("无 header -> 需要同意", PairRules.needsConsent(noHeader));
        check("无 header -> 不保留 token", !PairRules.keepsToken(noHeader));

        PairRules.Action emptyHeader = PairRules.decide(true, "T0", "");
        check("空 header -> REPLACE", emptyHeader == PairRules.Action.REPLACE);
        check("空 header -> 需要同意", PairRules.needsConsent(emptyHeader));

        // 3. 伪造/错误的 token 全部落回「必须同意」——修复前静默覆盖的入口
        String[] forged = {"T_X", "T0x", "t0", "T", "T00", "TTTTTTTTTTTTTTTTTTTTTTTTTTTTTTTTTTTTTTTTTTTTTTTT"};
        for (String f : forged) {
            PairRules.Action a = PairRules.decide(true, "T0", f);
            check("伪造 token [" + f + "] -> 需要同意", PairRules.needsConsent(a));
            check("伪造 token [" + f + "] -> 不保留 token", !PairRules.keepsToken(a));
        }

        // 4. 只有真正持有旧 token 才能免确认，且此时 token 保持不变
        PairRules.Action proof = PairRules.decide(true, "T0", "T0");
        check("持有旧 token -> UPDATE_ADDRESS", proof == PairRules.Action.UPDATE_ADDRESS);
        check("持有旧 token -> 免确认", !PairRules.needsConsent(proof));
        check("持有旧 token -> 保留 token", PairRules.keepsToken(proof));

        // 5. token 比较的边界
        check("空 vs 空 不算证明", !PairRules.tokenEquals("", ""));
        check("null vs 空 不算证明", !PairRules.tokenEquals(null, ""));
        check("空 vs 有值 不算证明", !PairRules.tokenEquals("", "T0"));
        check("长度不同 不算证明", !PairRules.tokenEquals("T0", "T0T0"));
        check("大小写敏感", !PairRules.tokenEquals("T0", "t0"));
        check("完全相同 才算证明", PairRules.tokenEquals("T0", "T0"));

        // 6. 核心安全属性：任何「不知道旧 token」的请求都不能免确认地改配对表
        String[] stored = {"T0", "0123456789abcdef0123456789abcdef0123456789abcdef"};
        for (String s : stored) {
            String[] guesses = {null, "", "x", s + "x", s.substring(0, s.length() - 1), s.toUpperCase()};
            for (String g : guesses) {
                if (g != null && g.equals(s)) continue;
                PairRules.Action a = PairRules.decide(true, s, g);
                check("不知道旧 token 就不能免确认", PairRules.needsConsent(a) && !PairRules.keepsToken(a));
            }
        }

        // 7. 广播能不能改写已配对地址——这是「不把 token 发给陌生人」的关键
        check("无认证记录 + 陌生地址 -> 不改",
                !PairRules.acceptAddressFromBroadcast("192.168.1.5", null, "192.168.1.99"));
        check("无认证记录 + 陌生地址(空认证) -> 不改",
                !PairRules.acceptAddressFromBroadcast("192.168.1.5", "", "192.168.1.99"));
        check("同地址改端口 -> 接受",
                PairRules.acceptAddressFromBroadcast("192.168.1.5", null, "192.168.1.5"));
        check("同地址改端口(有认证) -> 接受",
                PairRules.acceptAddressFromBroadcast("192.168.1.5", "192.168.1.5", "192.168.1.5"));
        check("认证过的新地址 -> 接受",
                PairRules.acceptAddressFromBroadcast("192.168.1.5", "192.168.1.7", "192.168.1.7"));
        check("认证过的新地址(大小写无关) -> 接受",
                PairRules.acceptAddressFromBroadcast("192.168.1.5", "FD00::1", "fd00::1"));
        check("未认证的新地址 -> 拒绝",
                !PairRules.acceptAddressFromBroadcast("192.168.1.5", "192.168.1.7", "192.168.1.9"));
        check("认证过 A 却声称 B -> 拒绝",
                !PairRules.acceptAddressFromBroadcast("192.168.1.5", "192.168.1.7", "192.168.1.8"));
        check("空地址 -> 拒绝", !PairRules.acceptAddressFromBroadcast("192.168.1.5", null, null));
        check("空地址(认证过) -> 拒绝", !PairRules.acceptAddressFromBroadcast("192.168.1.5", "192.168.1.5", ""));
        check("无记录 host + 认证过的地址 -> 接受",
                PairRules.acceptAddressFromBroadcast(null, "192.168.1.7", "192.168.1.7"));
        check("无记录 host + 未认证地址 -> 拒绝",
                !PairRules.acceptAddressFromBroadcast(null, null, "192.168.1.7"));

        System.out.println(failed == 0
                ? "PASS  " + passed + "/" + passed + " 项"
                : "FAILED  " + failed + " 项失败，" + passed + " 项通过");
        System.exit(failed == 0 ? 0 : 1);
    }
}
