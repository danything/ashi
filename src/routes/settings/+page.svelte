<script lang="ts">
  import { enhance } from "$app/forms";
  import { fromAction } from "svelte/attachments";

  let { data, form } = $props();

  const EFFORTS = ["low", "medium", "high", "xhigh", "max"];
  /** トークン数を 36.6M・370K のように縮めて出す */
  const tokens = (n: number) =>
    n >= 1e6
      ? `${(n / 1e6).toFixed(1)}M`
      : n >= 1e3
        ? `${Math.round(n / 1e3)}K`
        : String(n);
  const subscription = $derived(data.cfg.head === "claude-code");
  /** いまの値が選択肢に無ければ、それも選べるように足す */
  const withCurrent = (list: string[], v: string) =>
    list.includes(v) ? list : [...list, v];
</script>

<svelte:head><title>設定 | Ashi</title></svelte:head>

<div class="page-container stack sections">
  <div class="head">
    <h1>設定</h1>
  </div>
  <p class="small muted">
    設定はここだけで変える(状態ディレクトリの ashi.json
    に保存する)。保存すると次の 1 歩から効き、再起動は要らない。
    環境変数に置くのは鍵と置き場所だけ。
  </p>
  {#if data.legacyEnv.length}
    <p class="note warn small">
      {data.legacyEnv.join("・")} が環境変数に残っている。中身は取り込み済みで、もう読んでいないので消してよい。
    </p>
  {/if}
  {#if form?.saved}<p class="note ok small">
      保存した。次の 1 歩から効く。
    </p>{/if}

  <form
    method="POST"
    action="?/save"
    {@attach fromAction(enhance)}
    class="stack sections"
  >
    <section class="panel">
      <div class="panel-head"><h2>頭</h2></div>
      <div class="grid">
        <label>
          繋ぎ方
          <select name="head">
            <option
              value="claude-code"
              selected={data.cfg.head === "claude-code"}
              >Claude Code(サブスク)</option
            >
            <option value="api" selected={data.cfg.head === "api"}
              >Claude API(API キー、従量課金)</option
            >
          </select>
        </label>
        <label>
          モデル
          <select name="model">
            {#each withCurrent(data.models, data.cfg.model) as m (m)}
              <option value={m} selected={data.cfg.model === m}>{m}</option>
            {/each}
          </select>
        </label>
        <label>
          考える深さ(effort)
          <select name="effort">
            {#each EFFORTS as e (e)}
              <option value={e} selected={data.cfg.effort === e}>{e}</option>
            {/each}
          </select>
        </label>
      </div>
      <small class="muted">
        {subscription
          ? "サブスクは手元の Claude Code と使用量の上限を分け合う。effort を下げると考える量(出力)が減る。"
          : "API キーは使った分だけ課金される。下の 1 日の上限(ドル)で止まる。"}
      </small>
    </section>

    <section class="panel">
      <div class="panel-head"><h2>歩み</h2></div>
      <div class="grid">
        <label>
          1 日の歩数の上限
          <input
            type="number"
            name="maxStepsPerDay"
            min="1"
            max="1000"
            value={data.cfg.maxStepsPerDay}
          />
        </label>
        <label>
          1 歩の中で道具を使う往復の上限
          <input
            type="number"
            name="maxToolRounds"
            min="0"
            max="50"
            value={data.cfg.maxToolRounds}
          />
        </label>
        <label>
          確かめの問いをまとめて歩く本数
          <input
            type="number"
            name="verifyBatch"
            min="1"
            max="6"
            value={data.cfg.verifyBatch}
          />
        </label>
      </div>
      {#if !subscription}
        <div class="grid">
          <label>
            1 日の上限(ドル)
            <input
              type="number"
              name="budget.dailyUsd"
              min="0"
              step="0.5"
              value={data.cfg.budget.dailyUsd}
            />
          </label>
          <label>
            1 歩の上限(ドル)
            <input
              type="number"
              name="budget.stepUsd"
              min="0"
              step="0.1"
              value={data.cfg.budget.stepUsd}
            />
          </label>
        </div>
      {/if}
      <small class="muted"
        >トークンのほとんどは 1
        歩の中の道具の往復で、往復のたびに文脈を読み直す。減らすなら歩数か往復の上限がよく効く。</small
      >
    </section>

    <section class="panel">
      <div class="panel-head"><h2>よそ者との対話</h2></div>
      <input type="hidden" name="stranger.enabled:shown" value="1" />
      <label>
        <input
          type="checkbox"
          name="stranger.enabled"
          role="switch"
          checked={data.cfg.stranger.enabled}
        />
        内省のたびに、持ち主の地図を知らない別のモデルと話す
      </label>
      <div class="grid">
        <label>
          相手のモデル
          <select name="stranger.model">
            {#each withCurrent(data.models, data.cfg.stranger.model) as m (m)}
              <option value={m} selected={data.cfg.stranger.model === m}
                >{m}</option
              >
            {/each}
          </select>
        </label>
        <label>
          往復
          <input
            type="number"
            name="stranger.turns"
            min="1"
            max="6"
            value={data.cfg.stranger.turns}
          />
        </label>
      </div>
    </section>

    <section class="panel">
      <div class="panel-head"><h2>X</h2></div>
      <input type="hidden" name="x.enabled:shown" value="1" />
      <label>
        <input
          type="checkbox"
          name="x.enabled"
          role="switch"
          checked={data.cfg.x.enabled}
        />
        動かす(投稿・返信・メンションと、足跡の X を読む)
      </label>
      <div class="grid">
        <label>
          1 日の上限(ドル)
          <input
            type="number"
            name="x.dailyUsd"
            min="0"
            step="0.5"
            value={data.cfg.x.dailyUsd}
          />
        </label>
        <label>
          1 日の投稿
          <input
            type="number"
            name="x.maxPostsPerDay"
            min="0"
            value={data.cfg.x.maxPostsPerDay}
          />
        </label>
        <label>
          1 日の返信
          <input
            type="number"
            name="x.maxRepliesPerDay"
            min="0"
            value={data.cfg.x.maxRepliesPerDay}
          />
        </label>
        <label>
          メンションを見に行く間隔(分)
          <input
            type="number"
            name="x.mentionsEveryMinutes"
            min="1"
            value={data.cfg.x.mentionsEveryMinutes}
          />
        </label>
      </div>
      <small class="muted"
        >X の API は従量課金。アカウントをつなぐのは X
        の画面で。前の投稿の削除は、ここを止めていてもアカウントがつながっていれば回る。</small
      >
    </section>

    <section class="panel">
      <div class="panel-head"><h2>持ち主の足跡</h2></div>
      <input type="hidden" name="feeds:shown" value="1" />
      <p class="small muted">
        いつ読むかは頭が決める。行き先を空にした行は保存しない。
      </p>
      <div class="feeds">
        <span class="lab">名前</span><span class="lab">種類</span><span
          class="lab">行き先</span
        ><span class="lab">見出し</span><span class="lab">消す</span>
        {#each [...data.cfg.feeds, { id: "", kind: "rss", target: "", title: "" }] as f, i (i)}
          <input
            name="feed.id"
            value={f.id}
            placeholder="blog"
            aria-label="名前"
          />
          <select name="feed.kind" aria-label="種類">
            {#each data.feedKinds as k (k)}
              <option value={k} selected={f.kind === k}>{k}</option>
            {/each}
          </select>
          <input
            name="feed.target"
            value={f.target}
            placeholder={f.id ? "" : "RSS の URL か、ユーザー名"}
            aria-label="行き先"
          />
          <input name="feed.title" value={f.title ?? ""} aria-label="見出し" />
          {#if f.id}
            <input
              type="checkbox"
              name="feed.remove"
              value={String(i)}
              aria-label="消す"
            />
          {:else}
            <span></span>
          {/if}
        {/each}
      </div>
    </section>

    <!-- 主の操作は画面の下に置き、中身を送っても見えたままにする(操作の層に乗った主のボタン) -->
    <div class="cluster save-bar">
      <button type="submit">保存する</button>
    </div>
  </form>

  <details class="fold">
    <summary>全部の項目(JSON)</summary>
    <p class="small muted">
      上の欄に無い項目(休む時間・テーマの休ませ方・ニュースなど)もここで変えられる。範囲の外の値は丸める。
    </p>
    {#if form && "jsonError" in form}<p class="note err small">
        {form.jsonError}
      </p>{/if}
    <form
      method="POST"
      action="?/saveJson"
      {@attach fromAction(enhance)}
      class="stack"
    >
      <textarea name="json" rows="24" class="mono" spellcheck="false"
        >{form && "json" in form ? form.json : data.json}</textarea
      >
      <div class="cluster">
        <button type="submit" class="outline small">JSON で保存する</button>
      </div>
    </form>
  </details>

  <section class="panel">
    <div class="panel-head"><h2>話すときに使わない言い回し</h2></div>
    <p class="small muted">
      持ち主が「Claude
      っぽい」と言った言い回し。話すときに見せ、返す前に足が数えて、冒頭で使った・何度も使ったときは書き直させる。
      会話で指摘すると頭が足し、ここでも 1 行 1 つで直せる。「語句 /
      訳調」「語句 /
      口ぐせ」と書くと、英語の訳から来た言い方か、アシスタントの振る舞いかの札を付けられる。
    </p>
    {#if form && "phrasesSaved" in form}<p class="note ok small">
        保存した。次の返事から効く。
      </p>{/if}
    <form
      method="POST"
      action="?/savePhrases"
      {@attach fromAction(enhance)}
      class="stack"
    >
      <textarea name="phrases" rows="8" spellcheck="false"
        >{data.phrases
          .map((p) => (p.kind ? `${p.text} / ${p.kind}` : p.text))
          .join("\n")}</textarea
      >
      <div class="cluster">
        <button type="submit" class="outline small">保存する</button>
      </div>
    </form>
  </section>

  <section class="panel">
    <div class="panel-head"><h2>返事の冒頭と締め</h2></div>
    <p class="small muted">
      持ち上げ・クッション・締めの質問は、返事の最初と最後の文に出る。台帳の語句を禁じても、同じ働きの別の言い方にすり抜けることがあり、足では見分けられない。
      ここに直した後の返事の最初と最後の文を並べるので、すり抜けた言い回しを見つけたら下で台帳に足す。
    </p>
    {#if data.edges.length}
      <ul class="rows small">
        {#each data.edges as e (e.at)}
          <li>
            <span class="muted tiny nums"
              >{e.at.slice(5, 16).replace("T", " ")}</span
            >
            <span class="grow"
              >{e.first}{#if e.last}<span class="muted">
                  …
                </span>{e.last}{/if}</span
            >
          </li>
        {/each}
      </ul>
    {:else}
      <p class="empty">直した後の返事はまだ無い。</p>
    {/if}
    {#if form && "phraseAdded" in form}
      <p class="note small {form.phraseAdded ? 'ok' : 'warn'}">
        {form.phraseAdded
          ? `「${form.phraseAdded}」を台帳に足した。`
          : "足せなかった(2 字未満か、もう台帳にある)。"}
      </p>
    {/if}
    <form
      method="POST"
      action="?/addPhrase"
      {@attach fromAction(enhance)}
      class="cluster"
    >
      <input
        name="text"
        placeholder="すり抜けた言い回し(例: 理にかなって)"
        required
        class="grow"
      />
      <select name="kind" aria-label="札">
        <option value="">札なし</option>
        <option value="訳調">訳調</option>
        <option value="口ぐせ">口ぐせ</option>
      </select>
      <button type="submit" class="outline small">台帳に足す</button>
    </form>
  </section>

  <section class="panel">
    <div class="panel-head"><h2>話し方を直す前と後</h2></div>
    <p class="small muted">
      返事 1 通あたりの平均。ばらつきは変動係数(標準偏差 ÷
      平均)で、人の文章のほうが大きく、LLM
      は小さく揃いがち。持ち主の文章は渡された材料・ブログから取った基準線。言い回しは台帳の語句(引用の「」の中は数えない)。書き直しで
      (推測) の印やノートの ID が減った返事も数える。
    </p>
    <div class="overflow-auto">
      <table class="small nums">
        <thead
          ><tr
            ><th></th><th>返事</th><th>言い回し</th><th>文末のぼかし</th><th
              >質問で終わる</th
            ><th>見出し</th><th>太字</th><th>(推測)</th><th>あなた</th><th
              >私は</th
            ><th>文の長さのばらつき</th><th>段落の長さのばらつき</th><th
              >読点 / 100 字</th
            ><th>書き直し</th><th>印が減った</th></tr
          ></thead
        >
        <tbody>
          {#each data.style as g (g.label)}
            <tr>
              <th>{g.label}</th><td>{g.n}</td><td>{g.avg.phrases.toFixed(1)}</td
              ><td>{Math.round(g.avg.hedgeShare * 100)}%</td><td
                >{Math.round(g.avg.asks * 100)}%</td
              ><td>{g.avg.headings.toFixed(1)}</td><td
                >{g.avg.bold.toFixed(1)}</td
              ><td>{g.avg.guess.toFixed(1)}</td><td>{g.avg.anata.toFixed(1)}</td
              ><td>{g.avg.watashi.toFixed(1)}</td><td
                >{g.avg.sentenceCv.toFixed(2)}</td
              ><td>{g.avg.paragraphCv.toFixed(2)}</td><td
                >{(g.avg.commaRate * 100).toFixed(1)}</td
              ><td>{g.label === "持ち主の文章" ? "-" : g.rewritten}</td><td
                >{g.lostInRewrite}</td
              >
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
  </section>

  <section class="panel">
    <div class="panel-head"><h2>トークンの使用量</h2></div>
    <ul class="rows">
      <li>
        <span class="grow">今日</span>
        <span class="nums small"
          >{data.today.steps} 歩 ・ 入力 {tokens(data.today.inputTokens)} ・ 出力
          {tokens(data.today.outputTokens)}</span
        >
      </li>
      {#each data.history as h (h.day)}
        <li>
          <span class="grow">{h.day}</span>
          <span class="nums small"
            >{h.steps ?? 0} 歩 ・ 入力 {tokens(h.inputTokens)} ・ 出力 {tokens(
              h.outputTokens,
            )}</span
          >
        </li>
      {/each}
    </ul>
    <p class="tiny muted">
      入力はキャッシュの読み書きを含む。日ごとの記録は 2026-10-03 から。
    </p>
  </section>

  <section class="panel">
    <div class="panel-head"><h2>鍵</h2></div>
    <p class="small muted">
      鍵は環境変数で渡す(画面には出さない)。入っているかだけを見せる。
    </p>
    <ul class="rows">
      {#each Object.entries(data.secrets) as [k, ok] (k)}
        <li>
          <code class="grow">{k}</code>
          <span class="tag {ok ? 'ok' : ''}">{ok ? "入っている" : "無い"}</span>
        </li>
      {/each}
    </ul>
  </section>
</div>

<style>
  /* 節は地のまま、線でも面でも囲まず、見出しと余白で分ける */
  .sections {
    gap: var(--dp-space-6);
  }
  .grid {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(14rem, 1fr));
    gap: var(--dp-space-3) var(--dp-space-4);
  }
  /* 「保存する」は、欄を送っても下に見えたままにする。下のタブ(スマホの形)のすぐ上 */
  .save-bar {
    position: sticky;
    bottom: calc(var(--dp-gutter) + var(--dp-tabbar));
    z-index: var(--dp-z-dock);
    align-self: flex-start;
  }
  .feeds {
    display: grid;
    grid-template-columns: 1fr 7rem 2fr 1fr auto;
    gap: var(--dp-space-1) var(--dp-space-2);
    align-items: center;
    overflow-x: auto;
    /* 焦点の線(外側の 2px)が、巻く箱の端で欠けないように */
    padding: var(--dp-space-1);
  }
  .feeds :global(input),
  .feeds :global(select) {
    margin: 0;
  }
  .mono {
    font-family: var(--dp-font-mono);
    font-size: var(--dp-text-xs);
  }
  @media (max-width: 640px) {
    .feeds {
      grid-template-columns: 1fr 1fr;
    }
    .feeds .lab {
      display: none;
    }
  }
</style>
