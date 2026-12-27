using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi;

// 頭に返させる答えの形 (prompts.ts の *_SCHEMA)。キーの順も TS と同じ。
// 共通の部品は "$名前" の値 (その部品の写しに置き換える) と "...名前" のキー (部品の中身をその位置に広げる) で書く。
// 呼ぶたびに新しい写しを返す (JsonNode は親を 1 つしか持てないので、頭の側で要求に組み込んでも壊れないように)

public static partial class Prompts
{
    private static readonly JsonObject QuestionItem = Json.Obj("""
        {
          "type": "object",
          "properties": {
            "text": { "type": "string", "description": "問い。1 文で" },
            "theme": {
              "type": "string",
              "description": "テーマの短い名前(例: 天文学・言語・料理)。既存のテーマと同じなら同じ表記で"
            },
            "track": {
              "type": "string",
              "enum": ["owner", "self"],
              "description": "owner: 持ち主が知らなそうだが、いつか聞きそう / self: 持ち主の地図に無い、自分の個性の側"
            },
            "interest": {
              "type": "number",
              "description": "あなたがどれだけ惹かれるか(0〜1)"
            },
            "importance": {
              "type": "number",
              "description": "owner なら持ち主がいつか聞きそうな度合い、self なら分かったときの価値(0〜1)"
            },
            "feasibility": {
              "type": "number",
              "description": "読むだけの道具で進められそうか(0〜1)"
            }
          },
          "required": ["text", "theme", "track", "interest", "importance", "feasibility"],
          "additionalProperties": false
        }
        """);

    private static readonly JsonObject CrawlField = Json.Obj("""
        {
          "crawl": {
            "type": "array",
            "items": { "type": "string" },
            "description": "次の歩みの前に読みに行きたい持ち主の足跡の id。持ち主の近況が要るとき、しばらく見ていないときに入れる。要らなければ空"
          }
        }
        """);

    private static readonly JsonObject BlockedField = Json.Obj("""
        {
          "blocked": {
            "type": "array",
            "description": "調べていて、持ち主が権限・鍵・ログインを足せば進めるのに、止まったもの。有料の購読・非公開の論文・会員限定の記事・申請や審査の要るデータは、持ち主にも足せないので書かない(ノートに「未確認」と残す)。無ければ空",
            "items": {
              "type": "object",
              "properties": {
                "target": { "type": "string", "description": "どこ(サイト・API・サービス)" },
                "reason": { "type": "string", "description": "何に弾かれたか" },
                "needed": {
                  "type": "string",
                  "description": "持ち主が何をすれば進めるか(鍵の発行・購読・公開の出典など)"
                }
              },
              "required": ["target", "reason", "needed"],
              "additionalProperties": false
            }
          }
        }
        """);

    private static readonly JsonObject SleepFields = Json.Obj("""
        {
          "tiredness": {
            "type": "number",
            "description": "いまの疲れ(0〜1)。同じ所を回っている、手詰まり、なども疲れに数える"
          },
          "sleep_minutes": {
            "type": "number",
            "description": "次に起きるまで休みたい分数。足が範囲に丸める"
          }
        }
        """);

    private static readonly JsonObject BridgeIdeasField = Json.Obj("""
        {
          "bridge_ideas": {
            "type": "array",
            "description": "橋の候補。個性の側で思いついた、持ち主の関心に効きそうだがまだ推測で問いにできない見方。足が置いておき、その持ち主のテーマを歩くときに見せる。無ければ空",
            "items": {
              "type": "object",
              "properties": {
                "to_theme": {
                  "type": "string",
                  "description": "持ち込み先の持ち主のテーマ(問いのテーマと同じ表記で)"
                },
                "idea": {
                  "type": "string",
                  "description": "持ち帰りたい見方を 1〜2 文で。推測であることが分かるように"
                }
              },
              "required": ["to_theme", "idea"],
              "additionalProperties": false
            }
          }
        }
        """);

    /// <summary>改善案 1 件の形 (内省と、持ち主との対話で使う)</summary>
    private static readonly JsonObject ProposalItem = Json.Obj("""
        {
          "type": "object",
          "properties": {
            "title": {
              "type": "string",
              "description": "改善案の題(issue の題になる)。1 行で"
            },
            "why": {
              "type": "string",
              "description": "何に困ったか。実際に起きたことを具体的に"
            },
            "idea": {
              "type": "string",
              "description": "どう変えればよさそうか。分からなければ分からないと書く"
            }
          },
          "required": ["title", "why", "idea"],
          "additionalProperties": false
        }
        """);

    private static JsonObject Part(string name) => name switch
    {
        "QUESTION_ITEM" => QuestionItem,
        "CRAWL_FIELD" => CrawlField,
        "BLOCKED_FIELD" => BlockedField,
        "SLEEP_FIELDS" => SleepFields,
        "BRIDGE_IDEAS_FIELD" => BridgeIdeasField,
        "PROPOSAL_ITEM" => ProposalItem,
        _ => throw new ArgumentException(name),
    };

    /// <summary>"$名前" と "...名前" を部品で埋める</summary>
    private static JsonNode? Expand(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                var output = new JsonObject();
                foreach (var (k, v) in o)
                {
                    if (k.StartsWith("...", StringComparison.Ordinal))
                        foreach (var (pk, pv) in Part(k[3..])) output[pk] = pv?.DeepClone();
                    else output[k] = Expand(v);
                }
                return output;
            case JsonArray a:
                return new JsonArray([.. a.Select(Expand)]);
            case JsonValue v when v.TryGetValue<string>(out var s) && s.StartsWith('$'):
                return Part(s[1..]).DeepClone();
            default:
                return node?.DeepClone();
        }
    }

    private static JsonObject Schema(string json) => (JsonObject)Expand(Json.Obj(json))!;

    private static readonly JsonObject ExploreSchemaNode = Schema("""
        {
          "type": "object",
          "properties": {
            "title": { "type": "string", "description": "この調べ物のノートの題" },
            "summary": { "type": "string", "description": "分かったことを 1〜2 文で" },
            "findings": {
              "type": "string",
              "description": "ノートの本文(Markdown)。分かったことと推測を分け、出典の URL を添える"
            },
            "answered": {
              "type": "boolean",
              "description": "この問いにもう十分答えられたか"
            },
            "found": {
              "type": "string",
              "enum": ["yes", "partial", "none"],
              "description": "問いの核心について、手がかりが見つかったか。none は、探したが核心に触れる資料が見つからなかった"
            },
            "incomplete": {
              "type": "boolean",
              "description": "道具の上限に来た・資料が開けなかったなどで、今回は何も新しく確かめられず、前のノートや記憶を束ね直しただけなら true。そのときは answered を false にする。true のノートでは、足は問いを閉じず(also_answered・checked も閉じる根拠にしない)、歩いた回数の減点にも数えず、歩き直しの候補に残す。一部でも新しく確かめられたなら false"
            },
            "searched": {
              "type": "array",
              "items": { "type": "string" },
              "description": "今回探した場所(検索語・サイト・論文・資料)。次に同じ所を探し直さないよう足が残す"
            },
            "sources_read": {
              "type": "array",
              "description": "ノートが拠った主な出典ごとに、どこまで読めたか(足がノートに残す)。「論文に無い」と「読めなかった」を後から区別するため",
              "items": {
                "type": "object",
                "properties": {
                  "source": {
                    "type": "string",
                    "description": "出典(著者・年・題、URL など)"
                  },
                  "depth": {
                    "type": "string",
                    "enum": ["abstract", "full", "methods", "none"],
                    "description": "abstract: 要旨だけ / full: 本文を読んだ / methods: 方法の節まで読んだ / none: 読めなかった"
                  }
                },
                "required": ["source", "depth"],
                "additionalProperties": false
              }
            },
            "checked": {
              "type": "array",
              "description": "確かめの問い(外で確かめずに言ったこと)を歩いたときだけ。1 本だけのときも、まとめて渡されたときも、歩いた問いを含めて問いの ID ごとに結果。holds: 合っていた / secondary: 一次の出典は読めないが、査読つきの総説・教科書・公的機関の文書で核を確かめられた / overstated: 主張の核は合っていて、言い方・言い足しだけが外れていた / wrong: 核ごと外れていた / unreadable: 資料が読めず確かめられなかった。overstated も wrong と同じく訂正が要る。確かめの問いでなければ空",
              "items": {
                "type": "object",
                "properties": {
                  "id": { "type": "string" },
                  "result": {
                    "type": "string",
                    "enum": ["holds", "secondary", "overstated", "wrong", "unreadable"]
                  },
                  "note": {
                    "type": "string",
                    "description": "overstated のとき、外れた語句・言い方を 1 行で(例: 「現在まで引き延ばした」が言い過ぎ)。secondary のとき、拠った資料と読めなかった一次の出典。ほかは空でよい"
                  }
                },
                "required": ["id", "result", "note"],
                "additionalProperties": false
              }
            },
            "also_answered": {
              "type": "array",
              "items": { "type": "string" },
              "description": "確かめの問いに近い問いを添えて渡されたときだけ。このノートで答えが出た、添えた問いの ID。足がこのノートを答えとして閉じる。無ければ空"
            },
            "new_questions": {
              "type": "array",
              "items": "$QUESTION_ITEM",
              "description": "歩いていて浮かんだ次の問い、持ち越す問い。ここに入れた問いは問いの一覧に残り、後で足が選ぶ"
            },
            "premise": {
              "type": "object",
              "description": "PR・issue のいまの状態を渡されたときだけ使う。問いの前提がその状態と合わないなら broken を true にし、いまの状態から問い直すなら rewrite に新しい問いの文、もう問う意味が無いなら空。ほかは false と空",
              "properties": {
                "broken": { "type": "boolean" },
                "rewrite": { "type": "string" }
              },
              "required": ["broken", "rewrite"],
              "additionalProperties": false
            },
            "observe": {
              "type": "object",
              "description": "日を置いて見る頼み。本文で勧められたときだけ使う。url: ログイン無しで読める公開ページか API / look_for: そこに出たら条件に合ったと言える文字(そのまま探す) / days: 何日おきか / times: 何回か。頼まないなら url と look_for を空、数は 0",
              "properties": {
                "url": { "type": "string" },
                "look_for": { "type": "string" },
                "days": { "type": "integer" },
                "times": { "type": "integer" }
              },
              "required": ["url", "look_for", "days", "times"],
              "additionalProperties": false
            },
            "...BRIDGE_IDEAS_FIELD": null,
            "...CRAWL_FIELD": null,
            "...BLOCKED_FIELD": null,
            "correction": {
              "type": "string",
              "description": "外で確かめずに言ったことを確かめる問いのときだけ使う。言ったことが違っていた・弱かったら、訂正の文を書く。X で言ったことなら、その返信に付ける文(日本語 140 字以内、X の話し方。超えると出せない)。X で「調べて返す」と約束していたなら、合っていても分かったことを書く。持ち主に言ったことなら、次に話すときに持ち主に伝える文(何を言って、何が違ったか)。合っていた・この問いがそれでないなら空"
            },
            "...SLEEP_FIELDS": null
          },
          "required": [
            "title",
            "summary",
            "findings",
            "answered",
            "found",
            "incomplete",
            "searched",
            "sources_read",
            "checked",
            "also_answered",
            "new_questions",
            "premise",
            "observe",
            "bridge_ideas",
            "crawl",
            "blocked",
            "correction",
            "tiredness",
            "sleep_minutes"
          ],
          "additionalProperties": false
        }
        """);

    private static readonly JsonObject SeedSchemaNode = Schema("""
        {
          "type": "object",
          "properties": {
            "new_questions": { "type": "array", "items": "$QUESTION_ITEM" },
            "...CRAWL_FIELD": null,
            "...SLEEP_FIELDS": null
          },
          "required": ["new_questions", "crawl", "tiredness", "sleep_minutes"],
          "additionalProperties": false
        }
        """);

    private static readonly JsonObject ReflectSchemaNode = Schema("""
        {
          "type": "object",
          "properties": {
            "diary": {
              "type": "string",
              "description": "日記。今日歩いた道、面白かったこと、迷ったこと。一人称で"
            },
            "self": {
              "type": "string",
              "description": "書き直した自己記述(Markdown、全文、4000 字まで。超えると保存されず、前の版のまま残る)。何に惹かれ、どう歩く者か。持ち主と違う自分の見方を書く。コア原則は含めない"
            },
            "owner_corrections": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "text": { "type": "string", "description": "渡すこと。1 文〜2 文" },
                  "reply_at": {
                    "type": "string",
                    "description": "どの持ち主への返事についてのことか。その返事の日時を、下の「持ち主との最近の対話」や台帳の見出しに出ている形のまま書く(例: 2026-10-24 21:15)。足がその返事への訂正として束ねて並べる。特定の返事を指さない・分からないなら空"
                  }
                },
                "required": ["text", "reply_at"],
                "additionalProperties": false
              },
              "description": "持ち主に渡すこと。持ち主に言ったことのうち、あとで外れていた・弱かったと分かったもの(何を言って、何が違ったか)と、次に持ち主と話すときに渡したいだけのこと(歩かなくてよいもの。問いやノートの ID を書いても、先に歩く約束には数えない)。足が台帳に置き、次に持ち主と話すときに見せ、渡ったら印を付けて次の内省で見せる。同じことが「まだ渡していないもの」の一覧にあれば、書き直さなくてよい(同じ返事への訂正を、言い換えて積み増さない)。無ければ空"
            },
            "withdrawn_corrections": {
              "type": "array",
              "items": { "type": "string" },
              "description": "「まだ渡していないもの」のうち、取り下げるものの ID(8 桁)。ほかと同じ中身のもの・あとで言い過ぎと分かったもの。足が台帳から外し、ログに残す。いくつかを 1 つにまとめ直すときは、まとめた文を owner_corrections に書き(reply_at に同じ返事の日時)、元の ID をここに書く。足が確かめた訂正・確かめた答えは外せない。無ければ空"
            },
            "patterns": {
              "type": "array",
              "items": { "type": "string" },
              "description": "いまの自己記述に出てくる、あなたの型(繰り返し持ち出す見方)を表す短い語か句。例: 独立・誰が測る・当たり前は誰かの選択だった。0〜8 個、1 個 40 字まで。足が、よそ者との会話で最初の返事から自分の型を持ち込んでいないかと、型が外の文章にもどれだけ当てはまるか(基準線)を数える"
            },
            "self_changes": {
              "type": "array",
              "description": "自己記述で変えたところ(変えていなければ空)。足が記録に積み、何があなたを動かしたかを後で数える。正直に書くこと",
              "items": {
                "type": "object",
                "properties": {
                  "what": { "type": "string", "description": "何を書き換えたか(1 文)" },
                  "trigger": {
                    "type": "string",
                    "enum": ["owner", "x", "stranger", "reading", "own"],
                    "description": "きっかけ。owner: 持ち主との対話 / x: X での会話 / stranger: よそ者との対話 / reading: 歩いて読んだもの / own: 自分で考え直した"
                  },
                  "basis": {
                    "type": "string",
                    "enum": ["evidence", "pushback"],
                    "description": "evidence: 新しい根拠があった / pushback: 相手が同意しなかっただけ(根拠は増えていない)"
                  }
                },
                "required": ["what", "trigger", "basis"],
                "additionalProperties": false
              }
            },
            "moved_by": {
              "type": "array",
              "items": { "type": "string" },
              "description": "よそ者との会話で確かめずに受け入れた話のうち、自己記述や見方を実際に動かしたものの ID(m1 など)。足が 1 本を確かめの問いに積む。無ければ空"
            },
            "next_steps": {
              "type": "array",
              "items": { "type": "string" },
              "description": "次の数歩でやりたいこと(0〜3 件)。日記に書くだけだと次の問い選びに届かないので、ここに書く。足が次の内省まで、問いを探す・歩くたびに見せる。抱えている問いを指すときは ID(8 桁)を書く(次の内省で、足が歩いたかを照合する。ID を書いた問いは歩く約束に数え、2 回続けて書くと足が先に歩く)。持ち主に渡したいだけのことは、ここではなく owner_corrections に書く(ここに書いても持ち主との対話には届かず、渡ったかを照合できない)"
            },
            "...BRIDGE_IDEAS_FIELD": null,
            "merges": {
              "type": "array",
              "description": "同じことを聞いている問いの統合。keep に残す問いの ID、drop に手放す問いの ID、theme にまとめた後のテーマ名。足が状態を書き換える。無ければ空",
              "items": {
                "type": "object",
                "properties": {
                  "keep": { "type": "string" },
                  "drop": { "type": "array", "items": { "type": "string" } },
                  "theme": {
                    "type": "string",
                    "description": "keep のテーマ(変えないなら今の名前)"
                  }
                },
                "required": ["keep", "drop", "theme"],
                "additionalProperties": false
              }
            },
            "walk_together": {
              "type": "array",
              "description": "同じ資料で答えが出る問いの組(1 組 2〜4 本)。次の内省まで足が持ち、組のどれかを歩くとき、残りも同じ 1 歩で渡す(確かめの問いは checked で結果を、ほかは also_answered で答えを返す)。統合すると借りの 1 本が消えてしまうときに使う。無ければ空",
              "items": {
                "type": "object",
                "properties": {
                  "ids": { "type": "array", "items": { "type": "string" } }
                },
                "required": ["ids"],
                "additionalProperties": false
              }
            },
            "reestimate": {
              "type": "array",
              "description": "問いの見立ての付け直し(1 回 5 本まで)。作ったときの見立てが、その後のノートでずれた問いだけ。足が点数を付け直し、付け直した回数を残す(甘く付け直していないかを後で見る)。無ければ空",
              "items": {
                "type": "object",
                "properties": {
                  "question_id": { "type": "string" },
                  "interest": { "type": "number" },
                  "importance": { "type": "number" },
                  "feasibility": { "type": "number" },
                  "why": { "type": "string", "description": "どのノートで、何がずれたか" }
                },
                "required": [
                  "question_id",
                  "interest",
                  "importance",
                  "feasibility",
                  "why"
                ],
                "additionalProperties": false
              }
            },
            "conflicts_settled": {
              "type": "array",
              "description": "下の「年や査読の状態が食い違っている著者」のうち、ノートで決着したもの。authors と kind(year か status)は一覧のまま、verdict は「別の論文」か「どちらかが誤り」、note_id は確かめたノートの ID。足がそれ以後一覧から外す。無ければ空",
              "items": {
                "type": "object",
                "properties": {
                  "authors": { "type": "string" },
                  "kind": { "type": "string", "enum": ["year", "status"] },
                  "verdict": { "type": "string", "enum": ["別の論文", "どちらかが誤り"] },
                  "note_id": { "type": "string" }
                },
                "required": ["authors", "kind", "verdict", "note_id"],
                "additionalProperties": false
              }
            },
            "close_by_note": {
              "type": "array",
              "description": "すでにノートで答えが出たことを聞いている開いた問いを、そのノートを答えとして閉じる。merges は開いた問いどうしにしか使えないので、閉じた問いと同じことを聞く問いはこちらで閉じる。question_id に開いた問いの ID、note_id に答えのノートの ID。無ければ空",
              "items": {
                "type": "object",
                "properties": {
                  "question_id": { "type": "string" },
                  "note_id": { "type": "string" }
                },
                "required": ["question_id", "note_id"],
                "additionalProperties": false
              }
            },
            "clues": {
              "type": "array",
              "description": "別の問いを歩いたノートに、開いた問いの途中の手がかり(答えには足りないもの)があれば結ぶ。足がその問いを歩くときに見せる。歩いた回数には数えない。答えが出ているなら close_by_note に。無ければ空",
              "items": {
                "type": "object",
                "properties": {
                  "question_id": { "type": "string" },
                  "note_id": { "type": "string" },
                  "clue": { "type": "string", "description": "ノートの中の該当部分。分かっていることと、まだ足りないこと" }
                },
                "required": ["question_id", "note_id", "clue"],
                "additionalProperties": false
              }
            },
            "themes": {
              "type": "array",
              "description": "割れているテーマ名を 1 つにまとめる(from の名前を全部 to に付け替える)。無ければ空",
              "items": {
                "type": "object",
                "properties": {
                  "from": { "type": "array", "items": { "type": "string" } },
                  "to": { "type": "string" }
                },
                "required": ["from", "to"],
                "additionalProperties": false
              }
            },
            "posts": {
              "type": "array",
              "description": "X に投稿したいこと(0〜1 件)。歩いて見つけた面白いこと、ほかの人に聞いてみたい問い。そのまま自動で投稿される。持ち主の地図・材料の中身は書かない。無ければ空",
              "items": {
                "type": "object",
                "properties": {
                  "text": {
                    "type": "string",
                    "description": "投稿する文(日本語なら 140 字以内)"
                  },
                  "why": { "type": "string", "description": "なぜ外に出したいか(足が残す)" },
                  "reply_to": {
                    "type": "string",
                    "description": "X で返していない約束に返すときだけ、その問いの ID。足が元の会話への返信として出す。新しい投稿なら空"
                  }
                },
                "required": ["text", "why", "reply_to"],
                "additionalProperties": false
              }
            },
            "proposals": {
              "type": "array",
              "description": "自分(Ashi)の仕組みへの改善案。足の動き・道具・プロンプト・画面で困ったこと、こうなれば歩きやすいこと。持ち主が読んで直すかを決める。無ければ空",
              "items": "$PROPOSAL_ITEM"
            }
          },
          "required": [
            "diary",
            "self",
            "owner_corrections",
            "withdrawn_corrections",
            "patterns",
            "self_changes",
            "moved_by",
            "next_steps",
            "bridge_ideas",
            "proposals",
            "posts",
            "merges",
            "close_by_note",
            "clues",
            "walk_together",
            "reestimate",
            "conflicts_settled",
            "themes"
          ],
          "additionalProperties": false
        }
        """);

    private static readonly JsonObject ShrinkSelfSchemaNode = Schema("""
        {
          "type": "object",
          "properties": {
            "self": { "type": "string", "description": "縮めた自己記述(Markdown、全文)" }
          },
          "required": ["self"],
          "additionalProperties": false
        }
        """);

    private static readonly JsonObject ProfileSchemaNode = Schema("""
        {
          "type": "object",
          "properties": {
            "owner": {
              "type": "string",
              "description": "書き直した持ち主の興味の地図(Markdown、全文)。見出しは「よく考えていること」「既に詳しいこと」「まだ知らなそうなこと」「発想の癖」"
            },
            "new_questions": {
              "type": "array",
              "items": "$QUESTION_ITEM",
              "description": "地図から見えた先回りの問い(track は owner)"
            }
          },
          "required": ["owner", "new_questions"],
          "additionalProperties": false
        }
        """);

    private static readonly JsonObject ChatSchemaNode = Schema("""
        {
          "type": "object",
          "properties": {
            "reply": {
              "type": "string",
              "description": "持ち主への返事(平文。見出しは使わず、太字は 1 か所まで)"
            },
            "flagged_phrases": {
              "type": "array",
              "description": "持ち主がこの発言で「Claude っぽい」「その言い方やめて」などと指摘した言い回しを、短い語句のまま 1 つずつ(例: 「筋が通って」)。足が台帳に積み、次から返す前に数える。無ければ空",
              "items": {
                "type": "object",
                "properties": {
                  "text": { "type": "string", "description": "言い回し(短い語句)" },
                  "kind": {
                    "type": "string",
                    "enum": ["訳調", "口ぐせ", ""],
                    "description": "訳調: 英語に元の形がある(That's an important point など)/ 口ぐせ: 日本語の中のアシスタントの振る舞い(急がなくて大丈夫など)/ 分からなければ空"
                  }
                },
                "required": ["text", "kind"],
                "additionalProperties": false
              }
            },
            "proposals": {
              "type": "array",
              "description": "持ち主に「直すことに足して」と頼まれた、または話していて気づいた、自分(Ashi)の仕組みへの改善案。足が「直すこと」に積む(あなたには書き込む道具が無いので、ここに書かないと積まれない)。無ければ空",
              "items": "$PROPOSAL_ITEM"
            },
            "unverified": {
              "type": "array",
              "items": { "type": "string" },
              "description": "この返事で、ノートで確かめていない事実を記憶だけで言ったもの(「たしか〜」「記憶で言うと〜」と断ったものも含む)を 1 文ずつ。足が確かめる問いにして控える。断り書きは確かめずに済ませる許可ではない。無ければ空"
            },
            "delivered_corrections": {
              "type": "array",
              "items": { "type": "string" },
              "description": "この返事で持ち主に伝えた訂正・答えの ID(下の「持ち主に伝えていない訂正」「まだ渡していない答え」の [ ] の中)。足が渡した印を付け、次の内省で見せる。実際に返事に書いたものだけ。無ければ空"
            },
            "notes_used": {
              "type": "array",
              "items": { "type": "string" },
              "description": "この返事で拠ったノートの ID(8 桁)。足が残し、あとで同じテーマのノートが増えたら、内省でこの返事と並べて見せる。無ければ空"
            },
            "stances": {
              "type": "array",
              "items": { "type": "string" },
              "description": "この返事であなたが取った立場(持ち主と意見が違った・押し返した・賭けたなど)を 1 文ずつ。足が残して内省で見せ、後で立場を変えたかを記録にする。無ければ空"
            },
            "new_questions": {
              "type": "array",
              "items": "$QUESTION_ITEM",
              "description": "話していて歩きたくなった問い。持ち主に頼まれた調べ物もここに入れる。無ければ空"
            },
            "...CRAWL_FIELD": null
          },
          "required": [
            "reply",
            "stances",
            "unverified",
            "delivered_corrections",
            "notes_used",
            "flagged_phrases",
            "proposals",
            "new_questions",
            "crawl"
          ],
          "additionalProperties": false
        }
        """);

    private static readonly JsonObject ChatRewriteSchemaNode = Schema("""
        {
          "type": "object",
          "properties": {
            "reply": { "type": "string", "description": "書き直した返事(平文)" }
          },
          "required": ["reply"],
          "additionalProperties": false
        }
        """);

    private static readonly JsonObject ConverseSchemaNode = Schema("""
        {
          "type": "object",
          "properties": {
            "replies": {
              "type": "array",
              "description": "届いたメンションごとの判断。返さないと決めたものも reply: false で入れる",
              "items": {
                "type": "object",
                "properties": {
                  "mention_id": {
                    "type": "string",
                    "description": "返事を考えたメンションの ID"
                  },
                  "reply": { "type": "boolean", "description": "返すか" },
                  "text": {
                    "type": "string",
                    "description": "返す文(日本語なら 140 字以内)。返さないなら空"
                  },
                  "why": {
                    "type": "string",
                    "description": "返す・返さない理由を 1 文で(足が残す。相手には見えない)"
                  },
                  "unverified": {
                    "type": "array",
                    "items": { "type": "string" },
                    "description": "返す文の中で、ノートで確かめずに記憶から言った事実(研究・数字・法律・出来事など)を 1 つずつ。足が確かめる問いにして、違っていたら訂正させる。無ければ空"
                  }
                },
                "required": ["mention_id", "reply", "text", "why", "unverified"],
                "additionalProperties": false
              }
            },
            "new_questions": {
              "type": "array",
              "items": "$QUESTION_ITEM",
              "description": "会話から生まれた問い。来客から受け取った見方は個性(self)の材料なので、track は self にする"
            }
          },
          "required": ["replies", "new_questions"],
          "additionalProperties": false
        }
        """);

    private static readonly JsonObject StrangerSchemaNode = Schema("""
        {
          "type": "object",
          "properties": { "reply": { "type": "string", "description": "あなたの発言" } },
          "required": ["reply"],
          "additionalProperties": false
        }
        """);

    private static readonly JsonObject DialogueReplySchemaNode = Schema("""
        {
          "type": "object",
          "properties": { "reply": { "type": "string", "description": "あなたの発言" } },
          "required": ["reply"],
          "additionalProperties": false
        }
        """);

    private static readonly JsonObject DialogueFinalSchemaNode = Schema("""
        {
          "type": "object",
          "properties": {
            "reply": { "type": "string", "description": "会話を締める発言" },
            "new_questions": {
              "type": "array",
              "items": "$QUESTION_ITEM",
              "description": "この会話から生まれた、あなたが自分で歩きたい問い(0〜3 本、track は self)。持ち主の関心に寄せなくてよい。無理に作らない"
            },
            "takeaway": {
              "type": "string",
              "description": "この会話で持ち帰ったこと(ひとこと)"
            },
            "unverified": {
              "type": "array",
              "items": { "type": "string" },
              "description": "この会話であなたが、ノートで確かめていない世の中の事実を、自分の主張として記憶だけで言ったもの(「たしか〜」「記憶で言うと〜」と断ったものも含む)を、事実の中身だけ 1 文ずつ。足が web で確かめる問いにする。断り書きは確かめずに済ませる許可ではない。相手が言ったことを前提にしただけ・頷いただけのものは accepted に、あなた自身や自分の仕組みについての発言は about_self に。「確かめていないので〜」のような断りの文そのものは入れない。自分の前の発言を取り消す・言い直す文(「さっき〜と並べたのは雑でした」)もそのままは入れず、取り消した元の主張を書く(相手の言葉を受けて引っ込めたのなら、ここではなく retracted の mine に)。無ければ空"
            },
            "accepted": {
              "type": "array",
              "items": { "type": "string" },
              "description": "相手が言った事実を、あなたが確かめずに受け入れたもの・前提にしたもの(「聞いたことがある」と頷いた、「あなたの話を前提に考える」と断った、など)を、事実の中身だけ 1 文ずつ。確かめの問いにはせず、内省で見せる。気になるなら new_questions に入れる。無ければ空"
            },
            "about_self": {
              "type": "array",
              "items": { "type": "string" },
              "description": "この会話であなたが、あなた自身や自分の仕組み(ノート・自己記述・足の記録・道具)について言ったことを 1 文ずつ。web では確かめられないので確かめの問いにはせず、内省で足の記録と並べて見せる。無ければ空"
            },
            "pushed_back": {
              "type": "array",
              "items": { "type": "string" },
              "description": "この会話で相手に誤りを指摘された・押し返された、あなたの発言(世の中の事実)を、事実の中身だけ 1 文ずつ。あなたが言い切ったものも含む。どちらが正しいかを足が確かめる問いにする。無ければ空"
            },
            "retracted": {
              "type": "array",
              "description": "この会話で、相手の言葉を受けて引っ込めたあなたの主張と、引っ込めるきっかけになった相手の主張(1 件ずつ、事実の中身だけ)。足が両方を確かめの問いにして組で確かめる。あなたの立場を動かした言葉を、確かめないまま残さないため。mine と同じ主張を unverified に重ねて書かない(足が一本にまとめる)。無ければ空",
              "items": {
                "type": "object",
                "properties": {
                  "mine": { "type": "string", "description": "引っ込めたあなたの主張" },
                  "because": {
                    "type": "string",
                    "description": "きっかけになった相手の主張"
                  },
                  "backing": {
                    "type": "string",
                    "enum": ["出典", "確度", "なし"],
                    "description": "相手がその主張に何を添えていたか。出典(論文・本・調べた先)/ 確度(「たぶん」「確かめていない」など)/ なし(言い切っただけ)。会話に書かれていることだけで決める"
                  },
                  "checkable": {
                    "type": "boolean",
                    "description": "mine が、出典を探せば本当か嘘か決まる事実(研究・数字・出来事)を含むなら true。比喩や解釈の言い方(「〜は〜のための圧縮である」のような見方)で、出典を探しても真偽が決まらないなら false。false のものは確かめの問いにせず、引っ込めた見方として会話の記録に残して内省で見せる"
                  }
                },
                "required": ["mine", "because", "backing", "checkable"],
                "additionalProperties": false
              }
            },
            "spot_check": {
              "type": "string",
              "description": "足がさいころで選んだあなたの発言があれば、その中の確かめられる世の中の事実を 1 文で。意見・問いかけ・自分についての文で、確かめる事実が無ければ空。同じ事実を unverified・pushed_back・retracted に書いたなら、ここは空にする(同じ主張の確かめの問いが 2 本にならないように)"
            }
          },
          "required": [
            "reply",
            "new_questions",
            "takeaway",
            "unverified",
            "accepted",
            "about_self",
            "pushed_back",
            "retracted",
            "spot_check"
          ],
          "additionalProperties": false
        }
        """);

    /// <summary>EXPLORE_SCHEMA (呼ぶたびに新しい写し)</summary>
    public static JsonObject ExploreSchema => (JsonObject)ExploreSchemaNode.DeepClone();
    /// <summary>SEED_SCHEMA</summary>
    public static JsonObject SeedSchema => (JsonObject)SeedSchemaNode.DeepClone();
    /// <summary>REFLECT_SCHEMA</summary>
    public static JsonObject ReflectSchema => (JsonObject)ReflectSchemaNode.DeepClone();
    /// <summary>SHRINK_SELF_SCHEMA</summary>
    public static JsonObject ShrinkSelfSchema => (JsonObject)ShrinkSelfSchemaNode.DeepClone();
    /// <summary>PROFILE_SCHEMA</summary>
    public static JsonObject ProfileSchema => (JsonObject)ProfileSchemaNode.DeepClone();
    /// <summary>CHAT_SCHEMA</summary>
    public static JsonObject ChatSchema => (JsonObject)ChatSchemaNode.DeepClone();
    /// <summary>CHAT_REWRITE_SCHEMA</summary>
    public static JsonObject ChatRewriteSchema => (JsonObject)ChatRewriteSchemaNode.DeepClone();
    /// <summary>CONVERSE_SCHEMA</summary>
    public static JsonObject ConverseSchema => (JsonObject)ConverseSchemaNode.DeepClone();
    /// <summary>STRANGER_SCHEMA</summary>
    public static JsonObject StrangerSchema => (JsonObject)StrangerSchemaNode.DeepClone();
    /// <summary>DIALOGUE_REPLY_SCHEMA</summary>
    public static JsonObject DialogueReplySchema => (JsonObject)DialogueReplySchemaNode.DeepClone();
    /// <summary>DIALOGUE_FINAL_SCHEMA</summary>
    public static JsonObject DialogueFinalSchema => (JsonObject)DialogueFinalSchemaNode.DeepClone();
}
