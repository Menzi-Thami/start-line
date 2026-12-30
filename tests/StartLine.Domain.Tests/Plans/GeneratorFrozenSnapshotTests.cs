using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Plans;

/// <summary>
/// Versions 2 to 4, frozen as the next one arrived, and version 5 at each level. Saved plans and links on them must keep generating exactly as they did,
/// so each case is a hash of a whole plan, steps and run/walk included, taken before the version after it existed. If one fails, an old
/// version's behaviour changed: put it back rather than updating the hash. (Version 1 has <see cref="GeneratorV1SnapshotTests"/>.)
/// </summary>
public sealed class GeneratorFrozenSnapshotTests
{
    private static readonly DateOnly Today = new(2026, 10, 8);

    private static readonly DayOfWeek[] FiveDays = [DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    // Paces carry full double precision, and the last digit of Math.Pow can differ between Windows and Linux.
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter(), new TwelveDigits() } };

    private static readonly PlanParameters Marathon = new(
        Distance.Marathon, TimeSpan.FromHours(4), new DateOnly(2027, 2, 28), Today, FiveDays, DayOfWeek.Sunday, 40);

    /// <summary>The version 1 cases, and what only later versions do: coached weeks, run/walk, a chosen start and weeks away.</summary>
    private static readonly Dictionary<string, PlanParameters> Cases = new(GeneratorV1SnapshotTests.Cases)
    {
        ["marathon-coached"] = Marathon with { Coaching = EveryFormat() },
        ["marathon-run-walk"] = Marathon with { GoalTime = TimeSpan.FromHours(5.75), RunWalk = RunWalkMode.On },
        ["marathon-start-mid-week"] = Marathon with { StartOn = Today },
        ["marathon-weeks-away"] = Marathon with { RecoveryWeeks = [new DateOnly(2026, 12, 14)] },
    };

    private static readonly Dictionary<string, string> Expected = new()
    {
        ["v2-10k-experienced-6-days"] = "35E72FA0E2807E1C6835FC74A6CB2C517931596366EBCD049BDAC0F4968A4F31",
        ["v2-10k-new-4-days-strength"] = "16E4F938ED5B95C11281934B4ACF1215CB9B8302DCE9059C14DA52644CE83441",
        ["v2-10k-replan-injury"] = "769653DFEADDD560DB858DCE7E9B2F9771FEA60146AB1679711B2A1DD74A19C5",
        ["v2-5k-new-3-days"] = "CEB30CD031596511DFEE7B5CC12DE602B0868F19DEA6793D5EF9EC46E2DD250E",
        ["v2-5k-regular-5-days"] = "00EEEC86544DF8BAA6443490D5BD1630A9D0BD4FE7652F051CED67515AB9C4D4",
        ["v2-half-new-4-days"] = "D273CD123778E04131BC70B73FEAC5AB3BAABFCD0FF229AFAB780ADA4C6A434E",
        ["v2-half-regular-5-days"] = "F94C571E30879FB2828023D79E97222A17C9021A03E59D7F4C46DE7B16D13F0C",
        ["v2-half-replan-behind"] = "40F6B50C42E4A08C994BD08CE6A1A41201F7BD03089418530339DBA9C742C71D",
        ["v2-long-ultra-comrades-far-off"] = "A41823737CDEFA59E4EF27F3E8931EC695AA0FD56AAE5EB4B73871965840B738",
        ["v2-marathon-coached"] = "81D6149130D76EAB515C9E6155B0FB1A0DAD9E1F309371036D423A2A81D56286",
        ["v2-marathon-experienced-6-days-short"] = "D1C1CBF33C76F8097473C5CB5E621AA0DF8320B3E9F6B3B39C01720BF66817E0",
        ["v2-marathon-new-3-days"] = "D97B515785FB7F8CBBC1B97C52837604D95F5C0F5CF59D7A1CC20FFF4CD8BA8F",
        ["v2-marathon-regular-5-days"] = "967F431AB2EF59F37A922B570CEBAFDE1FC420910F0875BDC16BFBCCD1A02B0E",
        ["v2-marathon-replan-illness"] = "9E93855FF80635FBE04D9223CDFF6352DB23D04565031D804ACACE8FF0622296",
        ["v2-marathon-run-walk"] = "89F12C6680ECAC1AAE1E45E780FAE805E0771AF5BF97EBDC19613399432EEC35",
        ["v2-marathon-slow-runner-time-cap"] = "1F9A91165EC2C23A4F40C1DF3B613EDD23B619687F7BF17B624A5BF1043CD7DF",
        ["v2-marathon-start-mid-week"] = "E83F128D72EDD68BBE7DB72299E9A40E16020A66F9A33924FC0668449DDEC3BA",
        ["v2-marathon-weeks-away"] = "967F431AB2EF59F37A922B570CEBAFDE1FC420910F0875BDC16BFBCCD1A02B0E",
        ["v2-ultra-two-oceans"] = "69486F50C63740C64159870533A90849813BC0C3DCC78B5A1C95DBB4E9EAFF03",
        ["v3-10k-experienced-6-days"] = "35E72FA0E2807E1C6835FC74A6CB2C517931596366EBCD049BDAC0F4968A4F31",
        ["v3-10k-new-4-days-strength"] = "7962B713DA6866E15BB262AE2FCDA8F12724BE02AE9073A3A099C5CCFB390F08",
        ["v3-10k-replan-injury"] = "FD653B4DF566177EA569733748CDF24031677212903FF5755D50D57FBF228AF9",
        ["v3-5k-new-3-days"] = "DA13610A1ACDBA96BC1E3A397A3BCFE5362F846C66ABF75251DB6C903963482A",
        ["v3-5k-regular-5-days"] = "CFE43A147CCD08F58328C87032FF2E92B9D69C6FA49A219FA7A388C7BE324603",
        ["v3-half-new-4-days"] = "4A5EC6706666A1C4076983AFC52339F797F6F6ECBEDB8739ECC730E431595021",
        ["v3-half-regular-5-days"] = "40C3C1C352A43A66F4CB6F32DDD84CD72923219DA1C2ADB2D2D668779F4AF698",
        ["v3-half-replan-behind"] = "674CC304E344961870869ED5E2A945553BAA0EFCC3F580681DF300963DC4F8BA",
        ["v3-long-ultra-comrades-far-off"] = "62CE295A36C5FE1629DA60BEEA0B2E7D5EF46600828063D24E13FFEBE92F2AF3",
        ["v3-marathon-coached"] = "86883E8A77F7739F7237974FD9847975F027AF718FB999C4104C45F62CFAF384",
        ["v3-marathon-experienced-6-days-short"] = "D1C1CBF33C76F8097473C5CB5E621AA0DF8320B3E9F6B3B39C01720BF66817E0",
        ["v3-marathon-new-3-days"] = "9FF7F99C914595C7AB559E262A1C4232EC7D1B5C0E3E3C467D1CA0008B69E752",
        ["v3-marathon-regular-5-days"] = "97B67A52246ADF49B0F394215B23D0B5F91A16D400507D7480876C7D6B22555D",
        ["v3-marathon-replan-illness"] = "2D05DC60BBE55F333CDFF4AC24AFD82D872BDE743C938D2C8779DBA3D1231BFF",
        ["v3-marathon-run-walk"] = "124364A652A01545F1BD99A2A80EA41F5C03D5E6E0B2EE85C15D628574701658",
        ["v3-marathon-slow-runner-time-cap"] = "B4C9DD62296453DE05F409E5E67ACD103958AA199C0EB0BDB10AEEFBF16DBFE0",
        ["v3-marathon-start-mid-week"] = "BB9AA49B55FD86FEC797F542C1A6628BBDCE5EBA3FCB7868EC04C38C6863E832",
        ["v3-marathon-weeks-away"] = "1D6999A54F554AF645A52003858C69CC5FBEBAFCE535DDCE24A65B50018C51A5",
        ["v3-ultra-two-oceans"] = "69486F50C63740C64159870533A90849813BC0C3DCC78B5A1C95DBB4E9EAFF03",
        ["v4-10k-experienced-6-days"] = "35E72FA0E2807E1C6835FC74A6CB2C517931596366EBCD049BDAC0F4968A4F31",
        ["v4-10k-new-4-days-strength"] = "7962B713DA6866E15BB262AE2FCDA8F12724BE02AE9073A3A099C5CCFB390F08",
        ["v4-10k-replan-injury"] = "FD653B4DF566177EA569733748CDF24031677212903FF5755D50D57FBF228AF9",
        ["v4-5k-new-3-days"] = "DA13610A1ACDBA96BC1E3A397A3BCFE5362F846C66ABF75251DB6C903963482A",
        ["v4-5k-regular-5-days"] = "CFE43A147CCD08F58328C87032FF2E92B9D69C6FA49A219FA7A388C7BE324603",
        ["v4-half-new-4-days"] = "4A5EC6706666A1C4076983AFC52339F797F6F6ECBEDB8739ECC730E431595021",
        ["v4-half-regular-5-days"] = "40C3C1C352A43A66F4CB6F32DDD84CD72923219DA1C2ADB2D2D668779F4AF698",
        ["v4-half-replan-behind"] = "674CC304E344961870869ED5E2A945553BAA0EFCC3F580681DF300963DC4F8BA",
        ["v4-long-ultra-comrades-far-off"] = "62CE295A36C5FE1629DA60BEEA0B2E7D5EF46600828063D24E13FFEBE92F2AF3",
        ["v4-marathon-coached"] = "139E1FD215FFC51BC8F52438085965B53D2BB8BA4B34085EBE29383B77604D2B",
        ["v4-marathon-experienced-6-days-short"] = "1E3BC586753392136245FB9CCA26A040D767A6DEEF3909BF6979EFEE3E7E53AE",
        ["v4-marathon-new-3-days"] = "1979A293FDECAFBCAB01F35B216B9318133275387AD408BEC944762306E7A49B",
        ["v4-marathon-regular-5-days"] = "13835B6A20AB09493B5C2A766B2F0AEC5655688451FE86B1B09CA5502E87D4F7",
        ["v4-marathon-replan-illness"] = "1BA398C3A8BA235C9FD43C323ADA2305B4302F2CA03ED398AC33657D4027FE7D",
        ["v4-marathon-run-walk"] = "5341DDE2F5C882B30D5DE00D1E8A114D73F9E07445F74D0580DCD6D8AA343ACD",
        ["v4-marathon-slow-runner-time-cap"] = "B0CA5C83669D38A6D370562617D1A634CF80FE8F9528495DBC8EACCDC6AA5BCF",
        ["v4-marathon-start-mid-week"] = "7FB54D043E3CF9E6076B964F4A825A8F50AC5DAE34304E4F22B01A558FB85C9B",
        ["v4-marathon-weeks-away"] = "73477C4974C3045AEB54DCE0DFA998CF75AF8129DD441D5B4C7E25622B41D849",
        ["v4-ultra-two-oceans"] = "69486F50C63740C64159870533A90849813BC0C3DCC78B5A1C95DBB4E9EAFF03",
        ["v5-Easy-10k-experienced-6-days"] = "10DF6901201FB6D5ADD75CA431336BD6EAB25140F1B947D766C12E74B8F296FB",
        ["v5-Easy-10k-new-4-days-strength"] = "7E6EE721899FA20532125D30AD56772C56E210C6D3BA221B58F221FDBDF137F7",
        ["v5-Easy-10k-replan-injury"] = "013A35D4CD7DB2E5990DA19BA66F89F2763009152147E1CC92949BF7D7B72083",
        ["v5-Easy-5k-new-3-days"] = "41C616B0B98FF5100EC0C2AFB77D3FA63B3D0CC0668FC98B2C54CA6DA3EEEEFD",
        ["v5-Easy-5k-regular-5-days"] = "4003C6B5262981FE781108DDF5B1F9B592A9DB6F81B21CE768CD91F96CD0D65D",
        ["v5-Easy-half-new-4-days"] = "B008AC920DE25F9A1DFB20BA7AC98B6AB88C6B3D045DC8C3035015B2FE1B1873",
        ["v5-Easy-half-regular-5-days"] = "E5CF6EEE2C36D368395081101348CB023285E62BD64FE73416B4A899BF65F886",
        ["v5-Easy-half-replan-behind"] = "DE8B8C66573B19E14AFA0097D02D3F83426F7ACDC582BAB947A0ADB85C9FE33C",
        ["v5-Easy-long-ultra-comrades-far-off"] = "36A88BA59FC21607BA9C8748576942EEBCF27C6115A5260D72283F0023FCD912",
        ["v5-Easy-marathon-coached"] = "C866D18C04CF7983E79F1DFE51FE8C7744575A3BCA7CA10E074D220C344D9170",
        ["v5-Easy-marathon-experienced-6-days-short"] = "8D36641E0984C98ABA51AD3F6491731A9490F26C24A8A2F94D8F0F0A33921475",
        ["v5-Easy-marathon-new-3-days"] = "38FABAF6EA36C54B162E7B18757C2F10CC8AD5C2FE437799F4824501EA145CE1",
        ["v5-Easy-marathon-regular-5-days"] = "6B8182632384E162D278D182E8E4DF815B362A85DE8CFD2ED669ECC78080D346",
        ["v5-Easy-marathon-replan-illness"] = "27D70226EF4AB179D20437DD70047F5E18F689C0C8CC445DB2EB42A9407CA171",
        ["v5-Easy-marathon-run-walk"] = "891CCAF946906E029B034BFC1F6214A90445E2447C3A263A00854FA6494C76BA",
        ["v5-Easy-marathon-slow-runner-time-cap"] = "C14E196A37FD3C42DD8EF4BF89FB3C72BD16914CA67634C1D325A8B240466F5F",
        ["v5-Easy-marathon-start-mid-week"] = "E34E71629EB493D94561F9ADE9B77410FEC4317FA45F8BBBE9927302B6BBBD4D",
        ["v5-Easy-marathon-weeks-away"] = "D3AE62B6E007BB36EC42B33AA1EDCF58B1F5672267F4D9157924170CCB3ED414",
        ["v5-Easy-ultra-two-oceans"] = "5809C8627668AB66AB41B6B000DF1D33C38B0BF1E6904D90521C4F5063434CCA",
        ["v5-Medium-10k-experienced-6-days"] = "AEE8AAF4C47921BD4AA1E529D46F100D8E84A0880721529550FCD8506E5C4AB8",
        ["v5-Medium-10k-new-4-days-strength"] = "9C5DB3F6B6FBBA383E92FB4F3AA139C6EFAB6FF3B4427D15E01865CBE8AA2039",
        ["v5-Medium-10k-replan-injury"] = "BF617D77D0FE0A466891925951A22C5220FDFF5009A72D22CC6D5838A9211C60",
        ["v5-Medium-5k-new-3-days"] = "3D39B70E0ED731A6F295AA0DD28017DE720E74B2F31E8C5E03CB45A04F856BA4",
        ["v5-Medium-5k-regular-5-days"] = "F7E20301CEDCC50F86B9BA0B366F1EA6F164E71C24B8CF2D2850168F891F75C6",
        ["v5-Medium-half-new-4-days"] = "0C44A0361B60C7F35EB3782BB5798D9212921C5827FC8E130767D47DEB333101",
        ["v5-Medium-half-regular-5-days"] = "31134CE81DECB2FA0934AF5363756B4D8802BE8FAA166415074274C824C4A67C",
        ["v5-Medium-half-replan-behind"] = "B757B1C37237C6F6CB64A0403992B56F6573FD249A3F50F7756C02DC74CF970A",
        ["v5-Medium-long-ultra-comrades-far-off"] = "B9EC62C92FABA454DDE0F9DAA88F10D22845A50AAC1DABEE16DDB2449478893E",
        ["v5-Medium-marathon-coached"] = "05A10E2DFEA273F00AC4A12B43D30A404F5836F742AAB04163F529586B2355BA",
        ["v5-Medium-marathon-experienced-6-days-short"] = "12EA96021B91C691D0C8FBFE6B50E2428755AC0C05A1C11782CAD0AB36A3C6A1",
        ["v5-Medium-marathon-new-3-days"] = "07D8F6DCD3F8E20F78E96D058C16F97D6017B69D2830EE2C3C204CA6645B345B",
        ["v5-Medium-marathon-regular-5-days"] = "75EAF3487FD464236D9BF550F9BFBAFEF2D7D901B82EE38FC88127C118E2530D",
        ["v5-Medium-marathon-replan-illness"] = "34F9CF912E726DF25F037DAAD9F9A30AA4F5D023EF049A30C42D333A08D3F01D",
        ["v5-Medium-marathon-run-walk"] = "8698FF0DD8FB42DF26FE0ECCFD05EB999F8C017328E232B26484107467D8E7C6",
        ["v5-Medium-marathon-slow-runner-time-cap"] = "04A32A8E099E393767D889A74CDC86E8E3E78379ECEB4E55034B034B44C8A9F4",
        ["v5-Medium-marathon-start-mid-week"] = "C4BE605E1F57461E84109EC56FE150135D52F943DD3C01D161735E81CD63D80C",
        ["v5-Medium-marathon-weeks-away"] = "44A68C4146DF171CD9E0C8F99F9771ACC9C62E816D24583765499A7BB88B585D",
        ["v5-Medium-ultra-two-oceans"] = "A194243E0C4D193F5E8C6F64F6555EB6BD7DC73789C2D4AA237DA05C2ADAF22F",
        ["v5-Hard-10k-experienced-6-days"] = "30A262A519A46AD72C69222E67D8B8CB7CC060E497896733C121449223F2B3DA",
        ["v5-Hard-10k-new-4-days-strength"] = "7300846CD52F4FA89C6DA2BA0D0506B6D3AF1C9D6A6E58F5B401279610C2B3D9",
        ["v5-Hard-10k-replan-injury"] = "4A5EB990BAD5DC7451FA1C5E1DB29722550510331DB938FB01C9150AF04CA4FA",
        ["v5-Hard-5k-new-3-days"] = "D8515D1024F439D49BB5FAE4AEA1E6DED3E9C0BDC73B6BC1143614365318B0CD",
        ["v5-Hard-5k-regular-5-days"] = "834F5E88204ADB52C1E763A2900B50D92786022F6EE7B67FC0CE632CA5630976",
        ["v5-Hard-half-new-4-days"] = "99091F7DF61EB6A5F9CFBE0F7F334BAAB1E659FA7F503E8596B4F7E721267E0C",
        ["v5-Hard-half-regular-5-days"] = "519577C77770553F9D05C8C186996CD1744F0FEBDD3F8AE3370136B020739D73",
        ["v5-Hard-half-replan-behind"] = "64E12B4FBF1A8CFF9820877338CEF4EF37769AFB46CEA1EFCF295E500EBA33B6",
        ["v5-Hard-long-ultra-comrades-far-off"] = "D888ECF1102BED0038907C445B4B3BD7EA551496690049CBD9BA961AD4E6F893",
        ["v5-Hard-marathon-coached"] = "20CD13462648EABA7AB5050B92BE4F45B2CAF716823592A2EB306B242673A6E8",
        ["v5-Hard-marathon-experienced-6-days-short"] = "EC06B086B569BDF11A338A6D6AC4EAFC2B9132BF8A5C47E9FE726D55EEBF8D5A",
        ["v5-Hard-marathon-new-3-days"] = "3BBE858F84AD6F6225B2E712A3CD9441083691A7FF7A5D3E9B3A9FA3EA300CB2",
        ["v5-Hard-marathon-regular-5-days"] = "8A2573AE35FF2BB645BEB1D60BE5227AE24DC230B0C4A1D141015B8C9CCEA427",
        ["v5-Hard-marathon-replan-illness"] = "D4A5E5333D4463C4A2D7258ECFF3CCF3DCAAD16E18E9E00FFF5426B50D423664",
        ["v5-Hard-marathon-run-walk"] = "817EA44C7F4F7DD6D0422D7646069AA3076BC8A100ABF5A5F70AAA047A839B0B",
        ["v5-Hard-marathon-slow-runner-time-cap"] = "18FB0E7E1FDEB6697200321C8840176A78E8A43474605082556E07586D71030A",
        ["v5-Hard-marathon-start-mid-week"] = "E410D31BD7107F0A3E5C29CA177D4472CE9C7D33E3B602BC500C296064DA9275",
        ["v5-Hard-marathon-weeks-away"] = "144764B182E6B0A7D12769CF5BFF4DB978A8DD251D862D1EA86AA6717D84816F",
        ["v5-Hard-ultra-two-oceans"] = "62440887CBC9F12B8BFC0B3AD092EB12C26B51D8E16152B8C4C545E615046B91",
    };

    public static TheoryData<int, string> FrozenPlans()
    {
        var data = new TheoryData<int, string>();
        foreach (var version in new[] { 2, 3, 4 })
        {
            foreach (var name in Cases.Keys)
            {
                data.Add(version, name);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(FrozenPlans))]
    public void Version_2_to_4_plans_are_unchanged_byte_for_byte(int version, string name)
    {
        var plan = TrainingPlanGenerator.Generate(Cases[name] with { GeneratorVersion = version });

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(plan, Json))));
        hash.ShouldBe(Expected.GetValueOrDefault($"v{version}-{name}"), $"Version {version} output changed for {name}.");
    }

    public static TheoryData<string, string> LevelPlans()
    {
        var data = new TheoryData<string, string>();
        foreach (var level in Enum.GetNames<TrainingLevel>())
        {
            foreach (var name in Cases.Keys)
            {
                data.Add(level, name);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(LevelPlans))]
    public void Version_5_plans_are_unchanged_byte_for_byte(string level, string name)
    {
        var plan = TrainingPlanGenerator.Generate(Cases[name] with { GeneratorVersion = 5, Level = Enum.Parse<TrainingLevel>(level) });

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(plan, Json))));
        hash.ShouldBe(Expected.GetValueOrDefault($"v5-{level}-{name}"), $"Version 5 {level} output changed for {name}.");
    }

    /// <summary>A call a week from the second, through every long-run format, with a hold and a bigger or smaller hard session.</summary>
    private static CoachDecision[] EveryFormat() =>
    [
        .. Enumerable.Range(1, 15).Select(week => new CoachDecision(
            new DateOnly(2026, 10, 12).AddDays(7 * week), CoachVerdict.OnTrack, HoldVolume: week % 6 == 0, DoseStep: week % 3 - 1, CutbackNow: false,
            [CoachReason.RanAsPlanned], LongRun: (LongRunFormat)(week % 5))),
    ];

    private sealed class TwelveDigits : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetDouble();

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) =>
            writer.WriteRawValue(value.ToString("G12", CultureInfo.InvariantCulture));
    }
}
