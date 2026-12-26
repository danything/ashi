// つながりの図 (前は map/+page.svelte)。/map でだけ読む。3D の図は 3d-force-graph が描く
// (中身を描く処理なので、動きの決まり「CSS で透明度と transform だけ」の対象外)

import ForceGraph3D from "3d-force-graph";

import { esc, TRACK_LABEL, when } from "./format.ts";
import { onMove, onPage } from "./page.ts";

interface MapNode {
  id: string;
  kind: string;
  label: string;
  href?: string;
  track?: "owner" | "self";
  status?: string;
  theme?: string;
  weight: number;
  at: string;
}
interface MapLink {
  source: string;
  target: string;
  kind: string;
  strength?: number;
  at: string;
}
type GNode = MapNode & { x?: number; y?: number; z?: number };
type GLink = Omit<MapLink, "source" | "target"> & {
  source: string | GNode;
  target: string | GNode;
};
type Vec = { x: number; y: number; z: number };

const KIND_LABEL: Record<string, string> = {
  note: "ノート",
  origin: "出どころ",
  idea: "橋の候補",
  owner: "持ち主",
};
const STATUS_LABEL: Record<string, string> = {
  open: "開いている",
  answered: "答えた",
  dropped: "手放した",
  parked: "未測定の棚",
};

const css = (name: string) =>
  getComputedStyle(document.documentElement).getPropertyValue(name).trim();

function palette() {
  return {
    bg: css("--dp-bg") || "#fff",
    owner: css("--pico-primary") || "#0172ad",
    self: css("--ui-accent") || "#5f8f3e",
    closed: css("--dp-line-strong") || "#cfd5e2",
    note: css("--dp-muted") || "#555e70",
    origin: css("--dp-warn") || "#c79400",
    idea: "#8b6fd6",
    me: css("--dp-rec") || "#d93526",
    line: css("--dp-muted") || "#555e70",
  };
}
type Palette = ReturnType<typeof palette>;

const isClosed = (n: GNode) =>
  n.kind === "question" && n.status !== "open" && n.status !== "parked";

function nodeColor(n: GNode, c: Palette): string {
  if (n.kind === "question")
    return isClosed(n) ? c.closed : n.track === "owner" ? c.owner : c.self;
  if (n.kind === "note") return c.note;
  if (n.kind === "origin") return c.origin;
  if (n.kind === "idea") return c.idea;
  return c.me;
}

function linkColor(l: GLink, c: Palette): string {
  if (l.kind === "bridge") return c.self;
  if (l.kind === "idea") return c.idea;
  if (l.kind === "origin") return c.origin;
  if (l.kind === "merged") return c.closed;
  return c.line;
}

function tip(n: GNode): string {
  const kind =
    n.kind === "question"
      ? `${TRACK_LABEL[n.track ?? "owner"]}の問い`
      : (KIND_LABEL[n.kind] ?? "");
  return `<div class="map-tip"><small>${esc(kind)}${n.theme ? ` ・ ${esc(n.theme)}` : ""}</small><br>${esc(n.label.slice(0, 140))}</div>`;
}

/**
 * 同じテーマの点をゆるく寄せる力。テーマを点にすると全部がそこへ吸い寄せられたので、
 * 重心へ少しずつ引くだけにする
 */
function themeForce() {
  let nodes: GNode[] = [];
  const force = (alpha: number) => {
    const sum = new Map<
      string,
      { x: number; y: number; z: number; n: number }
    >();
    for (const n of nodes) {
      if (!n.theme || n.x === undefined) continue;
      const s = sum.get(n.theme) ?? { x: 0, y: 0, z: 0, n: 0 };
      s.x += n.x;
      s.y += n.y ?? 0;
      s.z += n.z ?? 0;
      s.n++;
      sum.set(n.theme, s);
    }
    const k = 0.05 * alpha;
    for (const n of nodes as (GNode & {
      vx?: number;
      vy?: number;
      vz?: number;
    })[]) {
      const s = n.theme ? sum.get(n.theme) : undefined;
      if (!s || s.n < 2 || n.x === undefined) continue;
      n.vx = (n.vx ?? 0) + (s.x / s.n - n.x) * k;
      n.vy = (n.vy ?? 0) + (s.y / s.n - (n.y ?? 0)) * k;
      n.vz = (n.vz ?? 0) + (s.z / s.n - (n.z ?? 0)) * k;
    }
  };
  force.initialize = (ns: object[]) => {
    nodes = ns as GNode[];
  };
  return force;
}

/**
 * ズーム(カメラの位置と向き)を端末ごとに覚える。配置とズームはライブラリの標準の自動計算に任せ、
 * こちらで動かさない(寄せ直しや配置の記憶は、かえって動きが不自然だった。持ち主の判断、2026-09-27)。
 * 覚えたときより点が ZOOM_RESET_NODES 個以上増えていたら、覚えたズームは使わず標準の表示に戻す
 */
const ZOOM_KEY = "ashi-map-zoom-v1";
const ZOOM_RESET_NODES = 50;

function loadZoom(nodes: number): { pos: Vec; target: Vec } | undefined {
  try {
    // 前の版が覚えていた配置は使わなくなったので消す
    localStorage.removeItem("ashi-map-positions-v1");
    const z = JSON.parse(localStorage.getItem(ZOOM_KEY) ?? "null") as {
      pos: Vec;
      target: Vec;
      nodes: number;
    } | null;
    if (!z) return undefined;
    if (nodes - z.nodes >= ZOOM_RESET_NODES) {
      localStorage.removeItem(ZOOM_KEY);
      return undefined;
    }
    return z;
  } catch {
    return undefined;
  }
}

function saveZoom(pos: Vec, target: Vec, nodes: number) {
  try {
    localStorage.setItem(ZOOM_KEY, JSON.stringify({ pos, target, nodes }));
  } catch {
    // 覚えられなくても困らない(次も標準の表示で出るだけ)
  }
}

/** 今の図。1 つだけ持つ */
let live: { move: () => void; end: () => void } | undefined;

function start(root: HTMLElement) {
  live?.end();
  live = undefined;
  const q = <T extends Element>(sel: string) => root.querySelector<T>(sel);
  const el = q<HTMLDivElement>("[data-canvas]");
  const playButton = q<HTMLButtonElement>("[data-play]");
  const range = q<HTMLInputElement>("[data-step]");
  const stat = q<HTMLElement>("[data-stat]");
  const detail = q<HTMLElement>("[data-detail]");
  if (!el || !playButton || !range || !stat || !detail) return;

  // 開いた時点の地図を見せる(歩みが進んだら開き直す)
  const data = JSON.parse(q("[data-map-data]")?.textContent ?? "{}") as {
    nodes?: MapNode[];
    links?: MapLink[];
  };
  const all: GNode[] = data.nodes ?? [];
  const links: MapLink[] = data.links ?? [];

  /** 時間を巻き戻す目盛り。点が生まれた時刻(分まで)を並べる */
  const steps = [...new Set(all.map((n) => n.at.slice(0, 16)))].sort();
  let step = steps.length - 1;
  let playing = false;
  let timer: ReturnType<typeof setInterval> | undefined;
  const show = { near: true, notes: true, closed: true };
  const cutoff = () => `${steps[step] ?? ""}\uffff`;

  range.max = String(steps.length - 1);
  range.value = String(step);
  playButton.disabled = steps.length < 2;

  let colors = palette();
  const graph = new ForceGraph3D(el, { controlType: "orbit" });

  const visible = (n: GNode): boolean => {
    if (n.at > cutoff()) return false;
    if (!show.notes && (n.kind === "note" || n.kind === "idea")) return false;
    if (!show.closed && isClosed(n)) return false;
    return true;
  };

  const apply = () => {
    const nodes = all.filter(visible);
    const ids = new Set(nodes.map((n) => n.id));
    const c = cutoff();
    const ls: GLink[] = links
      .filter(
        (l) =>
          l.at <= c &&
          (show.near || l.kind !== "near") &&
          ids.has(l.source) &&
          ids.has(l.target),
      )
      .map((l) => ({ ...l }));
    stat.textContent = `${when(steps[step])} まで ・ 点 ${nodes.length} ・ 線 ${ls.length}`;
    graph.graphData({ nodes, links: ls });
  };

  const set = (sel: string, text: string) => {
    const x = detail.querySelector<HTMLElement>(sel);
    if (x) x.textContent = text;
  };

  const select = (n: GNode | undefined) => {
    detail.hidden = !n;
    if (!n) return;
    const kind =
      n.kind === "question"
        ? `${TRACK_LABEL[n.track ?? "owner"]}・${STATUS_LABEL[n.status ?? ""] ?? n.status ?? ""}`
        : (KIND_LABEL[n.kind] ?? "");
    set("[data-detail-kind]", `${kind}${n.theme ? `・${n.theme}` : ""}`);
    set("[data-detail-label]", n.label);
    set("[data-detail-at]", when(n.at));
    const a = detail.querySelector<HTMLAnchorElement>("[data-detail-href]");
    if (a) {
      a.hidden = !n.href;
      a.href = n.href ?? "";
    }
  };

  const focus = (n: GNode) => {
    select(n);
    if (n.x === undefined) return;
    const d = 90;
    const r = 1 + d / (Math.hypot(n.x, n.y ?? 0, n.z ?? 0) || 1);
    graph.cameraPosition(
      { x: n.x * r, y: (n.y ?? 0) * r, z: (n.z ?? 0) * r },
      { x: n.x, y: n.y ?? 0, z: n.z ?? 0 },
      800,
    );
  };

  graph
    .width(el.clientWidth)
    .height(el.clientHeight)
    .backgroundColor(colors.bg)
    .showNavInfo(false)
    .nodeId("id")
    .nodeVal(
      (n) =>
        Math.max(1, (n as GNode).weight) *
        ((n as GNode).kind === "question" ? 2 : 1.5),
    )
    .nodeColor((n) => nodeColor(n as GNode, colors))
    .nodeOpacity(0.92)
    .nodeResolution(12)
    .nodeLabel((n) => tip(n as GNode))
    .linkColor((l) => linkColor(l as GLink, colors))
    .linkOpacity(0.35)
    .linkWidth((l) =>
      (l as GLink).kind === "near"
        ? 0
        : (l as GLink).kind === "bridge"
          ? 1.4
          : 0.6,
    )
    .linkDirectionalParticles((l) =>
      (l as GLink).kind === "parent" || (l as GLink).kind === "bridge" ? 2 : 0,
    )
    .linkDirectionalParticleSpeed(0.006)
    .linkDirectionalParticleWidth(1.6)
    .onNodeClick((n) => focus(n as GNode))
    .onBackgroundClick(() => select(undefined));
  graph.d3Force("theme", themeForce());
  apply();

  // 覚えたズームがあれば戻す(ライブラリが標準のカメラを置いた後に)
  const saved = loadZoom(all.length);
  if (saved)
    requestAnimationFrame(() =>
      graph.cameraPosition(saved.pos, saved.target, 0),
    );
  // 回したり寄ったりして手を止めたら、そのズームを覚える
  const controls = graph.controls() as {
    target?: Vec;
    addEventListener?: (type: string, fn: () => void) => void;
  };
  controls.addEventListener?.("end", () => {
    const p = graph.cameraPosition();
    const t = controls.target ?? { x: 0, y: 0, z: 0 };
    saveZoom(
      { x: p.x, y: p.y, z: p.z },
      { x: t.x, y: t.y, z: t.z },
      all.length,
    );
  });

  const size = new ResizeObserver(() =>
    graph.width(el.clientWidth).height(el.clientHeight),
  );
  size.observe(el);
  const dark = matchMedia("(prefers-color-scheme: dark)");
  const repaint = () => {
    colors = palette();
    graph.backgroundColor(colors.bg).refresh();
  };
  dark.addEventListener("change", repaint);

  // 目盛り・表示の切り替えで描き直す
  range.addEventListener("input", () => {
    step = Number(range.value);
    apply();
  });
  for (const box of root.querySelectorAll<HTMLInputElement>("[data-show]")) {
    box.addEventListener("change", () => {
      const k = box.dataset["show"] as keyof typeof show;
      show[k] = box.checked;
      apply();
    });
  }
  detail
    .querySelector("[data-detail-close]")
    ?.addEventListener("click", () => select(undefined));

  const setPlaying = (on: boolean) => {
    playing = on;
    const stopped = playButton.querySelector<HTMLElement>(
      "[data-when-stopped]",
    );
    const going = playButton.querySelector<HTMLElement>("[data-when-playing]");
    if (stopped) stopped.hidden = on;
    if (going) going.hidden = !on;
    clearInterval(timer);
    if (!on) return;
    timer = setInterval(() => {
      if (step >= steps.length - 1) setPlaying(false);
      else {
        step++;
        range.value = String(step);
        apply();
      }
    }, 500);
  };
  playButton.addEventListener("click", () => {
    if (!playing && step >= steps.length - 1) {
      step = 0;
      range.value = "0";
      apply();
    }
    setPlaying(!playing);
  });

  live = {
    // ほかの画面にいる間は描かない。戻る・進むで戻ったら続ける
    move: () => {
      if (root.isConnected) graph.resumeAnimation();
      else {
        setPlaying(false);
        graph.pauseAnimation();
      }
    },
    end: () => {
      setPlaying(false);
      size.disconnect();
      dark.removeEventListener("change", repaint);
      graph._destructor();
    },
  };
}

onPage("[data-map]", start);
onMove(() => live?.move());
