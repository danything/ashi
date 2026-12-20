<script lang="ts">
  import { enhance } from "$app/forms";

  import Icon from "#lib/components/Icon.svelte";
  import BlockedPane from "#lib/components/panes/BlockedPane.svelte";
  import { when } from "#lib/format.ts";
  import { fromAction } from "svelte/attachments";

  let { data } = $props();
</script>

<svelte:head><title>直すこと | Ashi</title></svelte:head>

<h1 class="sr-only">直すこと</h1>
<div class="panes">
  <section class="pane">
    <div class="pane-head">
      <span class="pane-name">改善案</span>
      <span class="count">{data.open.length} 件</span>
      <span
        class="hint"
        title="Ashi が内省で、自分の仕組みについて出した注文。直すかは持ち主が決める"
        >Ashi が内省で出した、自分の仕組みへの注文。直すかは持ち主が決める</span
      >
    </div>

    <div class="item-list">
      {#each data.open as p (p.id)}
        <article class="item prop">
          <div class="cluster">
            <strong class="grow">{p.title}</strong>
            {#if p.count > 1}<span class="tag warn">{p.count} 回出た</span>{/if}
            <span class="muted tiny nums">{when(p.lastAt)}</span>
          </div>
          <div class="two">
            <div>
              <h3 class="lab">困ったこと</h3>
              <div class="prose small">{@html p.whyHtml}</div>
            </div>
            <div>
              <h3 class="lab">こうすればよさそう</h3>
              <div class="prose small">{@html p.ideaHtml}</div>
            </div>
          </div>
          <div class="cluster">
            <a
              class="button small"
              href={p.newIssueUrl}
              target="_blank"
              rel="noopener noreferrer"
            >
              <Icon name="link" size={1} />issue にする
            </a>
            <form
              method="POST"
              action="?/filed"
              {@attach fromAction(enhance)}
              class="cluster"
            >
              <input type="hidden" name="id" value={p.id} />
              <input
                name="issueUrl"
                type="url"
                placeholder="作った issue の URL(任意)"
                aria-label="issue の URL"
                class="url"
              />
              <button type="submit" class="outline small"
                ><Icon name="check" size={1} />issue にした</button
              >
            </form>
            <span class="grow"></span>
            <form method="POST" action="?/done" {@attach fromAction(enhance)}>
              <input type="hidden" name="id" value={p.id} />
              <button type="submit" class="ghost small">直した</button>
            </form>
            <form
              method="POST"
              action="?/dismiss"
              {@attach fromAction(enhance)}
            >
              <input type="hidden" name="id" value={p.id} />
              <button type="submit" class="ghost small">見送る</button>
            </form>
          </div>
        </article>
      {:else}
        <p class="empty">いま開いている改善案は無い。</p>
      {/each}
    </div>

    {#if data.done.length}
      <details class="fold">
        <summary>直した・issue にした・見送った({data.done.length})</summary>
        <ul class="rows">
          {#each data.done as p (p.id)}
            <li>
              <span class="tag {p.status === 'dismissed' ? '' : 'ok'}"
                >{(
                  {
                    filed: "issue にした",
                    done: "直した",
                    dismissed: "見送った",
                  } as Record<string, string>
                )[p.status] ?? p.status}</span
              >
              <span class="grow small">
                {#if p.issueUrl}<a
                    href={p.issueUrl}
                    target="_blank"
                    rel="noopener noreferrer">{p.title}</a
                  >{:else}{p.title}{/if}
              </span>
              <form
                method="POST"
                action="?/reopen"
                {@attach fromAction(enhance)}
              >
                <input type="hidden" name="id" value={p.id} />
                <button type="submit" class="ghost mini">戻す</button>
              </form>
            </li>
          {/each}
        </ul>
      </details>
    {/if}
  </section>

  <section class="pane">
    <BlockedPane data={data.blocked} />
  </section>
</div>

<style>
  .prop {
    display: flex;
    flex-direction: column;
    gap: var(--dp-space-3);
  }
  /* 題は、札と日時に押されて数文字ずつに折れないよう、幅が足りなければ行を分ける */
  .prop strong {
    flex-basis: 14rem;
  }
  .lab {
    margin-bottom: var(--dp-space-1);
  }
  .url {
    width: 16rem;
    margin: 0;
    padding-block: 0.375rem;
    font-size: var(--dp-text-sm);
  }
</style>
