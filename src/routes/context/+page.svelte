<script lang="ts">
  import { enhance } from "$app/forms";

  import OwnerPane from "#lib/components/panes/OwnerPane.svelte";
  import { when } from "#lib/format.ts";
  import { fromAction } from "svelte/attachments";

  let { data, form } = $props();
  /** 橋の候補は増えていくので、新しいものだけ先に見せる */
  const BRIDGES_SHOWN = 6;
</script>

<svelte:head><title>頭の中 | Ashi</title></svelte:head>

<h1 class="sr-only">頭の中</h1>
<!-- 自分(自己記述)と持ち主の地図を並べる。個性が持ち主の写しになっていないかを見比べられるように -->
<div class="panes">
  <section class="pane">
    <div class="pane-head">
      <span class="pane-name">自分</span>
      <span
        class="hint"
        title="頭が内省のたびに書き直す自己記述と、次の一歩・よそ者との対話・橋の候補"
        >内省のたびに書き直す自己記述と、次の一歩・よそ者との対話・橋の候補</span
      >
    </div>
    {#if !data.coreOk}
      <p class="note warn small">
        core.md が承認なしに変わっている。足は歩くのを止めている。サーバーで <code
          >ashi core --accept</code
        > を実行すると再開する。
      </p>
    {/if}

    <!-- 自己記述は本文に見出しがあるので、面の見出しは付けない -->
    <section class="panel">
      <div class="prose">{@html data.self}</div>
    </section>

    {#if data.corrections.length}
      <section class="panel">
        <div class="panel-head">
          <h2>あなたに伝えていない訂正({data.corrections.length})</h2>
          <span class="fact">話題が合えば話す</span>
        </div>
        <ul class="item-list">
          {#each data.corrections as c (c.id)}<li class="item small">
              <span class="muted">{when(c.at).slice(5, 10)}</span>
              {c.text}
            </li>{/each}
        </ul>
        <!-- ここで読めば足りるときは、話さずに渡した印を付けられる(Ashi には次の内省で「画面で読んだ」と見せる) -->
        <form
          method="POST"
          action="?/read"
          {@attach fromAction(enhance)}
          class="cluster"
        >
          {#each data.corrections as c (c.id)}<input
              type="hidden"
              name="id"
              value={c.id}
            />{/each}
          <button type="submit" class="small outline">読んだ</button>
          <span class="tiny muted"
            >押すと、ここに並んでいる分に伝えた印が付く。話して聞くなら「訂正を聞かせて」と送る</span
          >
        </form>
      </section>
    {/if}
    {#if form?.read}<p class="note ok small">
        {form.read} 件に、読んだ印を付けた。
      </p>{/if}

    <section class="panel">
      <div class="panel-head">
        <h2>次の一歩</h2>
        <span class="fact">前回の内省で決めた</span>
      </div>
      {#if data.intentions.length}
        <ul class="item-list">
          {#each data.intentions as i, k (k)}<li class="item small">
              {i}
            </li>{/each}
        </ul>
      {:else}
        <p class="empty">まだ無い。</p>
      {/if}
    </section>

    <section class="panel">
      <div class="panel-head">
        <h2>よそ者との対話</h2>
        <span class="fact"
          >{data.stranger.enabled
            ? `内省の前に ${data.stranger.model} と ${data.stranger.turns} 往復`
            : "止めている"}</span
        >
      </div>
      <p class="small muted">
        持ち主の地図を知らない別のモデルと話して、個性の種を外から持ち込む。相手の関心の分野は足がさいころで選ぶ。
      </p>
      {#if data.dialogues.length}
        <div class="item-list">
          {#each data.dialogues as d (d.at)}
            <details class="fold dialogue item">
              <summary>
                <span class="grow">{d.takeaway || "持ち帰りは無し"}</span>
                <span class="tiny muted nums">{d.field}・{when(d.at)}</span>
              </summary>
              <div class="stack" style="--gap: var(--dp-space-3)">
                {#each d.turns as t, k (k)}
                  <p class="small turn {t.by}">
                    <strong>{t.by === "ashi" ? "Ashi" : d.field}</strong
                    >{t.text}
                  </p>
                {/each}
                {#if d.patterns?.length}
                  <p class="tiny muted">
                    最初の返事に出た自分の型の言葉:
                    {#each d.patterns as p (p.word)}<span
                        class="tag {p.strangerFirst ? '' : 'warn'}"
                        >{p.word}{p.strangerFirst
                          ? "(相手が先)"
                          : "(自分から)"}</span
                      >{/each}
                  </p>
                {/if}
                {#if d.added.length}
                  <div>
                    <p class="tiny muted">生まれた問い</p>
                    <ul class="rows">
                      {#each d.added as a, k (k)}<li class="small">
                          {a}
                        </li>{/each}
                    </ul>
                  </div>
                {/if}
              </div>
            </details>
          {/each}
        </div>
      {:else}
        <p class="empty">まだ話していない。次の内省の前に話す。</p>
      {/if}
    </section>

    <section class="panel">
      <div class="panel-head">
        <h2>橋の候補({data.bridges.length})</h2>
        <span class="fact">個性で思いついた、まだ推測の持ち帰り</span>
      </div>
      {#if data.bridges.length}
        <ul class="item-list">
          {#each data.bridges.slice(0, BRIDGES_SHOWN) as b (b.id)}
            <li class="item small bridge">
              <span class="grow"
                >{b.idea}<span class="sub">{b.toTheme}</span></span
              >
              {#if b.fromNoteId}<a class="tiny" href="/notes/{b.fromNoteId}"
                  >元のノート</a
                >{/if}
            </li>
          {/each}
        </ul>
        {#if data.bridges.length > BRIDGES_SHOWN}
          <details class="more">
            <summary class="small"
              >残り {data.bridges.length - BRIDGES_SHOWN} 件</summary
            >
            <ul class="item-list">
              {#each data.bridges.slice(BRIDGES_SHOWN) as b (b.id)}
                <li class="item small bridge">
                  <span class="grow"
                    >{b.idea}<span class="sub">{b.toTheme}</span></span
                  >
                  {#if b.fromNoteId}<a class="tiny" href="/notes/{b.fromNoteId}"
                      >元のノート</a
                    >{/if}
                </li>
              {/each}
            </ul>
          </details>
        {/if}
      {:else}
        <p class="empty">まだ無い。</p>
      {/if}
    </section>

    <details class="fold">
      <summary>コア原則(人が書く・頭は変えられない)</summary>
      <div class="prose small">{@html data.core}</div>
    </details>
    <details class="fold">
      <summary>頭に渡している system の全文</summary>
      <pre class="small">{data.system}</pre>
    </details>
    <details class="fold">
      <summary
        >足の設定(範囲に丸めた後。変えるのは<a href="/settings">設定</a
        >で)</summary
      >
      <pre class="small">{data.config}</pre>
    </details>

    <section class="panel">
      <div class="panel-head">
        <h2>学びをリセット</h2>
      </div>
      <p class="small">
        問い({data.counts.questions})・ノート({data.counts
          .notes})・日記・自己記述・橋の候補・よそ者との対話・次の一歩・歩数({data
          .counts.steps})を白紙に戻す。 消さずに状態ディレクトリの
        <code>archive/</code> に移すので、あとから戻せる。コア原則・設定・持ち主の地図と渡した材料・改善案は残す。
      </p>
      {#if form?.resetMessage}<p class="note err small">
          {form.resetMessage}
        </p>{/if}
      {#if form?.archive}<p class="note ok small">
          リセットした。前の学びは {form.archive} にある。
        </p>{/if}
      {#if data.stepping}
        <p class="note warn small">
          いま歩いている途中です。休みに入ってから押してください。
        </p>
      {/if}
      <form
        method="POST"
        action="?/reset"
        {@attach fromAction(enhance)}
        class="cluster"
      >
        <input
          name="confirm"
          placeholder="確かめに「リセット」と入れる"
          aria-label="確かめ"
          class="confirm"
          autocomplete="off"
        />
        <button type="submit" class="small danger" disabled={data.stepping}
          >学びをリセットする</button
        >
      </form>
    </section>
  </section>

  <section class="pane">
    <!-- /owner の actions の結果も、この画面の form に届く -->
    <OwnerPane
      data={data.owner}
      form={form as { message?: string; added?: string } | null}
    />
  </section>
</div>

<style>
  .confirm {
    width: 16rem;
    margin: 0;
  }
  pre {
    margin: 0;
    white-space: pre-wrap;
  }
  .bridge {
    align-items: flex-start;
  }
  .more {
    margin-top: var(--dp-space-2);
  }
  .dialogue summary {
    display: flex;
    align-items: baseline;
    gap: var(--dp-space-2);
  }
  /* 会話は地にそのまま並べる(吹き出しで囲まない)。話し手は頭の太字で分かる */
  .turn {
    margin: 0;
  }
  .turn strong {
    margin-right: var(--dp-space-2);
  }
</style>
