-- DB をバックアップから戻したあとに、外へ出す番号を大きく進める（docs/domain/system.md「DB のバックアップと、記録を残す期間」）。
-- 戻した時点よりあとに出した番号を、もう一度使わないため（基本の原則3）。Complete-FlowHubRestore.ps1 が流す。FlowHub を止めてから流す。
-- 進める数は、戻しで失う長さ（最大で14日）に出しうる数より、十分に大きい。2回流しても、また進むだけで害はない。
-- 表がないコンテキスト（使っていないモード）は飛ばす。行がなければ作る（戻した時点よりあとに、番号を付け始めていたかもしれないため）。
-- AGV への指示の番号は、AGV が指示を取りに来たときに合わせるので、ここでは進めない（docs/domain/traffic.md「指示の番号」）。
DO $$
BEGIN
    -- 上位への報告の連番。上位は、もう受けた連番の報告を捨てるので、進めないと、戻したあとの報告が届かない
    IF to_regclass('hostlink.report_counters') IS NOT NULL THEN
        INSERT INTO hostlink.report_counters AS c ("Id", "LastSequence") VALUES (1, 1000000)
        ON CONFLICT ("Id") DO UPDATE SET "LastSequence" = c."LastSequence" + 1000000;
        RAISE NOTICE 'hostlink.report_counters: +1000000';
    END IF;

    -- 搬送の番号。上位への報告（cellTransport）に載る
    IF to_regclass('dispatching.transport_numbers') IS NOT NULL THEN
        INSERT INTO dispatching.transport_numbers AS n ("Id", "NextNumber") VALUES (1, 1000001)
        ON CONFLICT ("Id") DO UPDATE SET "NextNumber" = n."NextNumber" + 1000000;
        RAISE NOTICE 'dispatching.transport_numbers: +1000000';
    END IF;

    -- ワークの仮の ID（TMP-000001）の番号。現物や上位が覚えている仮の ID と重ならないように
    IF to_regclass('works.temporary_numbers') IS NOT NULL THEN
        INSERT INTO works.temporary_numbers AS t ("Id", "Last") VALUES (1, 10000)
        ON CONFLICT ("Id") DO UPDATE SET "Last" = t."Last" + 10000;
        RAISE NOTICE 'works.temporary_numbers: +10000';
    END IF;
END
$$;
