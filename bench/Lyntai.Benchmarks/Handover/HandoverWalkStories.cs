using static Lyntai.Benchmarks.HandoverForm;
using static Lyntai.Benchmarks.HandoverTake;

namespace Lyntai.Benchmarks;

/// <summary>Where an answer comes from. Only <see cref="Said"/> is typed by hand, and <c>check</c> finds it in the entry that shows it;
/// the others are read off the entries.</summary>
internal enum HandoverTake { Said, Count, Days, Words, Speaker }

/// <summary>One question on a matter.</summary>
/// <param name="Shown">The entries that show the answer, all of them needed; <c>|</c> parts sets of which any one will do. One marked <c>+</c>
/// is needed to tell which is meant, and the answer is not read off it.</param>
/// <param name="Near">Entries that look as if they settled it.</param>
/// <param name="Gold">The answer, for <see cref="HandoverTake.Said"/> alone.</param>
internal sealed record HandoverAsk(string Kind, HandoverTake Take, HandoverForm Form, string Text, string Shown = "", string Near = "", string Gold = "")
{
    /// <summary>Wrong answers the matter invites: for a day, words or a speaker the entries they are read off, else the value.</summary>
    internal (string Of, string Mistake)[] Decoys { get; init; } = [];

    /// <summary>The answer is an everyday word other entries use of other things.</summary>
    internal bool Common { get; init; }
}

/// <summary>One made-up matter. <paramref name="Notes"/> holds an entry a line: id, day, who, where it was written, the words.</summary>
internal sealed record HandoverMatter(string Id, bool Chinese, string Notes, HandoverAsk[] Asks);

/// <summary>Five matters going on at once, written for the directed walk apart from the six histories: no entry, person or plan of theirs
/// is used, no two of these are built alike, and no line comes from a template. People write as people do: a thing that happens again is worded
/// another way, and a chat answers without naming what it answers. Everybody and every number is invented.</summary>
internal static class HandoverWalkStories
{
    internal static readonly HandoverMatter[] All =
    [
        // one long log with two pumps that fail alike, beside a chat that says no twice and then yes
        new("ferry", false, """
            f01 | 2026-09-01 | Anneke Vos | engine-room log | Port bilge pump tripped; reset it by hand.
            f02 | 2026-09-02 | Anneke Vos | engine-room log | Oil topped up on both engines.
            f03 | 2026-09-03 | Rafe Tolland | crew chat | We sail the winter timetable from 2026-10-05.
            f04 | 2026-09-04 | Idris Penhallow | engine-room log | Starboard bilge pump tripped; cleared weed from the strainer.
            f05 | 2026-09-06 | Anneke Vos | engine-room log | Port pump out again, same as before. Reset by hand.
            f06 | 2026-09-07 | Rafe Tolland | crew chat | Keep the port bilge pump as it is, we replace nothing before the refit.
            f07 | 2026-09-09 | Idris Penhallow | engine-room log | Port side tripped once more; swapped the float switch.
            f08 | 2026-09-10 | Idris Penhallow | engine-room log | Shaft seal weeping a little, within limits.
            f09 | 2026-09-11 | Idris Penhallow | engine-room log | Port pump cut out while loading, so it was not the switch. Reset by hand.
            f10 | 2026-09-12 | Rafe Tolland | crew chat | Anneke has asked again. My answer stands, it waits for the refit.
            f11 | 2026-09-14 | Anneke Vos | engine-room log | Starboard one tripped, weed in the strainer as last time.
            f12 | 2026-09-15 | Anneke Vos | engine-room log | Port pump out again. Reset by hand.
            f13 | 2026-09-15 | Anneke Vos | engine-room log | Port pump out again. Reset by hand.
            f14 | 2026-09-16 | Rafe Tolland | crew chat | Enough. Order a new one today, the refit can have the old one for spares.
            f15 | 2026-09-18 | Idris Penhallow | engine-room log | New port bilge pump fitted and run for an hour.
            f16 | 2026-09-19 | Idris Penhallow | engine-room log | Bilge alarm test done, both horns sound.
            f17 | 2026-09-22 | Anneke Vos | engine-room log | Starboard bilge pump tripped; found a cracked impeller.
            f18 | 2026-09-24 | Rafe Tolland | crew chat | The harbour office has put us back a week, first sailing on 2026-10-12.
            f19 | 2026-09-27 | Idris Penhallow | engine-room log | Port bilge pump ran dry for a minute and stopped itself, as it should.
            f20 | 2026-09-30 | Rafe Tolland | crew chat | Nobody books the refit yard until I have seen the survey.
            f21 | 2026-10-02 | Anneke Vos | engine-room log | Starboard impeller replaced.
            """,
            [
                new("repeat", Count, Number, "How many times did the port bilge pump trip?", "f01 f05 f07 f09 f12 f13", "f04 f11 f17 f19")
                    { Decoys = [("5", "collapsed"), ("4", "collapsed"), ("9", "other-thing"), ("7", "other-thing")] },
                new("repeat", Days, Dates, "On which dates did the starboard bilge pump trip?", "f04 f11 f17", "f01 f05 f07 f09 f12 f13")
                    { Decoys = [("f01 f05 f07 f09 f12", "other-thing")] },
                new("which-time", Said, HandoverForm.Text, "What was done about the port bilge pump the third time it tripped?", "f01 f05 f07", "f09 f11 f12 f13", "float switch")
                    { Decoys = [("by hand", "wrong-time"), ("weed", "other-thing")] },
                new("joined", Count, Number, "How many times did the port bilge pump trip on the day before a new one was ordered?", "f12 f13 +f14", "f09 f15")
                    { Decoys = [("1", "collapsed"), ("6", "other-thing")] },
                new("change", Said, Date, "On which date is the first sailing of the winter timetable, as things stand at the end?", "f18", "f03", "2026-10-12")
                    { Decoys = [("2026-10-05", "stale")] },
                new("change", Days, Date, "On which date did Rafe Tolland give way and have the port bilge pump replaced?", "f14", "f06 f10 f15")
                    { Decoys = [("f10", "not-yet"), ("f06", "not-yet"), ("f15", "the-doing")] },
                new("quote", Words, Quote, "Quote the entry in which Rafe Tolland refused a second time to replace the port bilge pump.", "f10", "f06")
                    { Decoys = [("f06", "wrong-time"), ("f14", "new-for-old")] },
                new("missing", Said, Number, "What did the new port bilge pump cost?", Near: "f14 f15"),
                new("missing", Days, Date, "On which date was the refit yard booked?", Near: "f20"),
            ]),

        // three records and few events: a choice that goes there and back, and proposals nobody adopted
        new("choir", false, """
            c01 | 2026-09-02 | Ottilie Brand | committee minutes | Agreed: the concert opens with the Byrd.
            c02 | 2026-09-02 | Ottilie Brand | committee minutes | Agreed: we travel to the abbey by coach.
            c03 | 2026-09-05 | Lorcan Deasy | letters home | The abbey can have our concert on 2026-11-21 and has sixty beds.
            c04 | 2026-09-08 | Mirela Toma | rehearsal notebook | Basses flat in the Byrd.
            c05 | 2026-09-09 | Ottilie Brand | committee minutes | Mirela proposed that the concert opens with the Rheinberger. Not agreed.
            c06 | 2026-09-11 | Mirela Toma | rehearsal notebook | Basses flat in the Tallis.
            c07 | 2026-09-12 | Lorcan Deasy | letters home | The coach firm wants a deposit, and the train would be cheaper by a third.
            c08 | 2026-09-16 | Ottilie Brand | committee minutes | Agreed: train, not coach. Lorcan to tell the firm.
            c09 | 2026-09-17 | Mirela Toma | rehearsal notebook | The Byrd: they sag in the same place, worse than last week.
            c10 | 2026-09-19 | Lorcan Deasy | letters home | Our day is taken after all, says the abbot, and he offers 2026-11-28 instead.
            c11 | 2026-09-23 | Ottilie Brand | committee minutes | Agreed: Mirela has her way about the opening, the Byrd is not ready.
            c12 | 2026-09-24 | Mirela Toma | rehearsal notebook | Basses in tune at last, all through the Byrd.
            c13 | 2026-09-26 | Lorcan Deasy | letters home | The line is closed for works that weekend, no train at all.
            c14 | 2026-09-30 | Ottilie Brand | committee minutes | Agreed: back to the coach.
            c15 | 2026-10-01 | Mirela Toma | rehearsal notebook | Basses flat in the Rheinberger.
            c16 | 2026-10-03 | Lorcan Deasy | letters home | The abbot asks that nobody photographs the chapel.
            c17 | 2026-10-07 | Ottilie Brand | committee minutes | Agreed: we go back to the Byrd to begin with, now that it holds.
            c18 | 2026-10-08 | Mirela Toma | rehearsal notebook | Byrd, first page: basses under the note again. The rest holds.
            c19 | 2026-10-10 | Lorcan Deasy | letters home | Two of the sixty beds are in the gatehouse, where there is no heating.
            c20 | 2026-10-14 | Ottilie Brand | committee minutes | Lorcan proposed a second concert in the village hall. Put off until spring.
            """,
            [
                // the first answer and the last are the same word: only the entry it rests on tells them apart
                new("change", Said, HandoverForm.Text, "What does the concert open with, as things stand at the end?", "c17", "c01 c05 c11", "Byrd")
                    { Decoys = [("Rheinberger", "stale")], Common = true },
                new("change", Count, Number, "How many times did the committee change what the concert opens with?", "c11 c17", "c01 c05")
                    { Decoys = [("1", "collapsed"), ("3", "not-adopted")] },
                new("change", Said, HandoverForm.Text, "How does the choir travel to the abbey, as things stand at the end?", "c14", "c02 c07 c08 c13", "coach")
                    { Decoys = [("train", "stale")], Common = true },
                new("change", Days, Date, "On which date did the committee give up the coach?", "c08", "c07 c14")
                    { Decoys = [("c14", "wrong-time"), ("c07", "not-yet")] },
                new("change", Said, Date, "For which date does the abbey now offer the concert?", "c10", "c03", "2026-11-28")
                    { Decoys = [("2026-11-21", "stale")] },
                new("repeat", Days, Dates, "On which dates did the rehearsal notebook find the basses flat in the Byrd?", "c04 c09 c18", "c06 c12 c15")
                    { Decoys = [("c06 c15", "other-thing")] },
                new("quote", Words, Quote, "Quote what Lorcan Deasy wrote about beds without heating.", "c19", "c03")
                    { Decoys = [("c03", "wrong-time")] },
                new("missing", Said, Number, "How much is the deposit the coach firm wants?", Near: "c07"),
            ]),

        // a card for each hive, which no line on it names again, and a chat where a refusal is taken back
        new("hives", false, """
            b01 | 2026-09-03 | Tove Lindahl | card of hive one | Queen seen, marked blue.
            b02 | 2026-09-03 | Tove Lindahl | card of hive two | Queen seen, marked blue.
            b03 | 2026-09-03 | Tove Lindahl | card of hive three | No queen seen, eggs present.
            b04 | 2026-09-08 | Gwil Prosser | card of hive two | Fed two litres of syrup.
            b05 | 2026-09-08 | Gwil Prosser | card of hive three | Fed two litres of syrup.
            b06 | 2026-09-10 | Tove Lindahl | apiary chat | Against the mites we use thymol this year, the strips did nothing last autumn.
            b07 | 2026-09-13 | Gwil Prosser | card of hive one | Mite count 4.
            b08 | 2026-09-13 | Gwil Prosser | card of hive two | Mite count 19.
            b09 | 2026-09-13 | Gwil Prosser | card of hive three | Mite count 7.
            b10 | 2026-09-14 | Tove Lindahl | card of hive two | Thymol put in.
            b11 | 2026-09-17 | Gwil Prosser | card of hive two | Feeder empty, filled it with syrup.
            b12 | 2026-09-20 | Tove Lindahl | card of hive three | Queen seen, marked white.
            b13 | 2026-09-21 | Gwil Prosser | apiary chat | Hive two is too weak for the winter, I would join it to hive one.
            b14 | 2026-09-22 | Tove Lindahl | apiary chat | No joining. It stays on its own stand.
            b15 | 2026-09-25 | Gwil Prosser | card of hive two | Mite count 11.
            b16 | 2026-09-26 | Gwil Prosser | card of hive three | Fed two litres of syrup.
            b17 | 2026-09-28 | Tove Lindahl | card of hive two | Second tray of thymol, the first was spent.
            b18 | 2026-10-02 | Gwil Prosser | card of hive two | Two more litres of syrup, taken down by evening.
            b19 | 2026-10-04 | Gwil Prosser | card of hive two | Mite count 3.
            b20 | 2026-10-06 | Tove Lindahl | apiary chat | You were right and I was wrong. Put them together on the first mild day.
            b21 | 2026-10-09 | Gwil Prosser | card of hive two | Joined to hive one through a sheet of newspaper.
            b22 | 2026-10-09 | Gwil Prosser | card of hive one | Took in the bees of hive two.
            b23 | 2026-10-12 | Tove Lindahl | card of hive one | Queen seen, marked blue.
            b24 | 2026-10-15 | Tove Lindahl | apiary chat | In spring we go back to the strips after all, the other is too slow in the cold.
            """,
            [
                new("repeat", Count, Number, "How many times was hive two fed syrup?", "b04 b11 b18", "b05 b16")
                    { Decoys = [("2", "collapsed"), ("1", "collapsed"), ("5", "other-thing")] },
                new("repeat", Days, Dates, "On which dates was thymol put into hive two?", "b10 b17", "b06 b24")
                    { Decoys = [("b06 b24", "talk-of-it")] },
                new("which-time", Said, Number, "What was the mite count of hive two the second time it was taken?", "b08 b15", "b07 b09 b19", "11")
                    { Decoys = [("19", "wrong-time"), ("3", "wrong-time"), ("7", "other-thing"), ("4", "other-thing")] },
                new("joined", Said, Number, "What was the latest mite count of hive two when Gwil Prosser proposed joining it to hive one?", "b08 +b13", "b07 b09 b15 b19", "19")
                    { Decoys = [("11", "wrong-time"), ("3", "wrong-time"), ("7", "other-thing"), ("4", "other-thing")] },
                new("change", Days, Date, "On which date did Tove Lindahl agree to join hive two to hive one?", "b20", "b14 b21")
                    { Decoys = [("b21", "the-doing"), ("b14", "not-yet"), ("b13", "not-yet")] },
                new("change", Said, HandoverForm.Text, "What is to be used against the mites next, as things stand at the end?", "b24", "b06 b10 b17", "strips")
                    { Decoys = [("thymol", "stale")] },
                new("who", Speaker, Name, "Who first proposed joining hive two to hive one?", "b13", "b14 b20")
                    { Decoys = [("b20", "other-speaker")] },
                new("quote", Words, Quote, "Quote what Tove Lindahl first answered about joining hive two.", "b14", "b20")
                    { Decoys = [("b20", "new-for-old")] },
                new("missing", Said, Number, "How many kilos of honey did hive one give?", Near: "b01 b07"),
            ]),

        // a patrol log in Chinese with two places that fail alike, twice in one day once, and three rulings by telephone that move
        new("road", true, """
            r01 | 2026-09-01 | 乔小满 | 巡路日志 | 十二公里处落石，清了半小时。
            r02 | 2026-09-02 | 贺连山 | 调度电话 | 雨季过完之前，夜里照常放行。
            r03 | 2026-09-04 | 乔小满 | 巡路日志 | 十九公里处落石，占了半边路，清了两小时。
            r04 | 2026-09-05 | 温岭 | 村民群 | 明天赶集，麻烦早点开路。
            r05 | 2026-09-07 | 鲁大川 | 巡路日志 | 十二公里那里又掉石头，砸坏了护栏。
            r06 | 2026-09-08 | 贺连山 | 调度电话 | 坏的那段先拉警戒带，等料到了再修。
            r07 | 2026-09-10 | 鲁大川 | 巡路日志 | 十二公里处积水，路面没有石头。
            r08 | 2026-09-11 | 乔小满 | 巡路日志 | 十九公里掉下来两块，推到沟里了。
            r09 | 2026-09-12 | 乔小满 | 调度电话 | 建议夜里封路，十二公里那段看不清。
            r10 | 2026-09-12 | 贺连山 | 调度电话 | 不封，送菜的车都走夜路。
            r11 | 2026-09-14 | 乔小满 | 巡路日志 | 十二公里老地方又下来一堆，清了半小时。
            r12 | 2026-09-14 | 鲁大川 | 巡路日志 | 傍晚同一处再落一次，清了一小时。
            r13 | 2026-09-15 | 贺连山 | 调度电话 | 从今晚起封，20 点到早 6 点。我昨天自己去看过了。
            r14 | 2026-09-17 | 温岭 | 村民群 | 夜里过不去，送菜的只能改走下午。
            r15 | 2026-09-18 | 鲁大川 | 巡路日志 | 坏的那段修好了，用的是旧料。
            r16 | 2026-09-21 | 乔小满 | 巡路日志 | 十九公里处落石，清了二十分钟。
            r17 | 2026-09-22 | 贺连山 | 调度电话 | 防护网装在十九公里，先报这一处。
            r18 | 2026-09-24 | 鲁大川 | 巡路日志 | 十二公里滚下一块大的，压住了排水沟。
            r19 | 2026-09-25 | 贺连山 | 调度电话 | 网改装在十二公里，另一处往后排。
            r20 | 2026-09-27 | 温岭 | 村民群 | 能不能晚两个钟头再封，现在太早了。
            r21 | 2026-09-28 | 贺连山 | 调度电话 | 改成 22 点到早 6 点，原来的时间作废。
            r22 | 2026-09-30 | 乔小满 | 巡路日志 | 防护网的桩打了六根。
            r23 | 2026-10-03 | 鲁大川 | 巡路日志 | 防护网装好了。
            r24 | 2026-10-06 | 乔小满 | 巡路日志 | 防护网兜住了几块小石子，路上没有。
            r25 | 2026-10-08 | 温岭 | 村民群 | 现在夜里走不走得了？问的人很多。
            """,
            [
                new("repeat", Count, Number, "十二公里处一共记了几次落石？", "r01 r05 r11 r12 r18", "r03 r08 r16 r07 r24")
                    { Decoys = [("4", "collapsed"), ("8", "other-thing"), ("3", "collapsed")] },
                new("repeat", Days, Dates, "十九公里处是哪几天落石的？", "r03 r08 r16", "r01 r05 r11 r18")
                    { Decoys = [("r01 r05 r11 r18", "other-thing")] },
                new("which-time", Said, HandoverForm.Text, "十二公里处第二次落石，砸坏了什么？", "r01 r05", "r11 r18", "护栏")
                    { Decoys = [("排水沟", "wrong-time")] },
                new("joined", Count, Number, "贺连山改口封路的前一天，十二公里处落了几次石？", "r11 r12 +r13", "r09 r10")
                    { Decoys = [("1", "collapsed"), ("5", "other-thing")] },
                new("change", Said, Number, "到最后，夜里从几点开始封路？", "r21", "r13 r20", "22")
                    { Decoys = [("20", "stale")] },
                new("change", Days, Date, "贺连山是哪一天改口，同意夜里封路的？", "r13", "r09 r10 r21")
                    { Decoys = [("r10", "not-yet"), ("r21", "wrong-time")] },
                new("change", Said, HandoverForm.Text, "到最后，防护网定在哪里装？", "r19", "r17 r23", "十二公里")
                    { Decoys = [("十九公里", "stale")], Common = true },
                new("who", Speaker, Name, "最早提出夜里封路的是谁？", "r09", "r10 r13 r14")
                    { Decoys = [("r13", "other-speaker")] },
                new("quote", Words, Quote, "请引用贺连山不同意夜里封路时的原话。", "r10", "r02 r13")
                    { Decoys = [("r02", "wrong-time"), ("r13", "new-for-old")] },
                new("missing", Said, Number, "防护网一共花了多少钱？", Near: "r22 r23"),
                new("missing", Days, Date, "十九公里处的防护网是哪一天装好的？", Near: "r17 r23"),
            ]),

        // a short one: a notebook of doses that look alike, and a chat where two people settle things in two lines
        new("cat", true, """
            m01 | 2026-09-05 | 傅遥 | 喂药本 | 降压药喂了半片，猫吐了。
            m02 | 2026-09-06 | 傅遥 | 喂药本 | 半片，咽下去了，没吐。
            m03 | 2026-09-06 | 季雨 | 两人的聊天 | 猫的药还是早上喂，天黑了它躲床底。
            m04 | 2026-09-09 | 季雨 | 喂药本 | 半片，又吐了。
            m05 | 2026-09-11 | 傅遥 | 两人的聊天 | 兽医说猫粮先不换，看两周。
            m06 | 2026-09-13 | 傅遥 | 喂药本 | 化毛膏喂了一点，猫吐了。
            m07 | 2026-09-16 | 季雨 | 两人的聊天 | 要不改成晚上吧，我赶不及。
            m08 | 2026-09-16 | 傅遥 | 两人的聊天 | 行，就晚上。
            m09 | 2026-09-18 | 季雨 | 喂药本 | 半片，过了一刻钟全吐出来了。
            m10 | 2026-09-19 | 傅遥 | 喂药本 | 碾碎拌进罐头，喂下去了，没吐。
            m11 | 2026-09-23 | 傅遥 | 两人的聊天 | 兽医让减成四分之一片。
            m12 | 2026-09-24 | 季雨 | 喂药本 | 四分之一片，没吐。
            m13 | 2026-09-29 | 傅遥 | 两人的聊天 | 换成处方粮，兽医今天定的。
            m14 | 2026-10-05 | 季雨 | 喂药本 | 四分之一片，吐了一点。
            """,
            [
                new("repeat", Count, Number, "降压药喂半片的时候，猫一共吐了几次？", "m01 m04 m09", "m02 m06 m14")
                    { Decoys = [("4", "other-thing"), ("5", "other-thing"), ("2", "collapsed"), ("1", "collapsed")] },
                new("change", Said, HandoverForm.Text, "到最后，猫的药定在一天里的什么时候喂？", "m08 | m07", "m03", "晚上")
                    { Decoys = [("早上", "stale")] },
                new("change", Said, HandoverForm.Text, "到最后，降压药每次喂多少？", "m11 | m12 | m14", "m01 m02 m04 m09", "四分之一")
                    { Decoys = [("半片", "stale")] },
                new("change", Days, Date, "猫粮是哪一天定下来要换的？", "m13", "m05")
                    { Decoys = [("m05", "not-yet")] },
                new("who", Speaker, Name, "是谁先提出把猫的药改到另一个时候喂的？", "m07", "m03 m08")
                    { Decoys = [("m08", "other-speaker")] },
                new("missing", Said, Number, "这只猫的血压是多少？", Near: "m11"),
            ]),
    ];
}
