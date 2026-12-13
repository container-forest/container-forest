import { useSyncExternalStore } from "react";

/**
 * The sidebar's per-browser choices, kept in `localStorage` like the language and the theme: which stacks are pinned,
 * whether Administration is folded, and whether the sidebar is an icon rail. Each is a tiny store, so the pin button on
 * a stack's page and the sidebar show the same state at once.
 */
export interface StoredState<T> {
  get: () => T;
  set: (value: T) => void;
  subscribe: (listener: () => void) => () => void;
}

export function storedState<T>(key: string, parse: (raw: unknown) => T | undefined, fallback: T): StoredState<T> {
  const listeners = new Set<() => void>();
  let cached: { raw: string | null; value: T } | undefined;

  const read = (): T => {
    let raw: string | null = null;
    try {
      raw = localStorage.getItem(key);
    } catch {
      // Storage can be off (private mode, policies): the default is fine.
    }

    if (cached?.raw === raw) {
      return cached.value;
    }

    let value = fallback;
    if (raw !== null) {
      try {
        value = parse(JSON.parse(raw)) ?? fallback;
      } catch {
        value = fallback;
      }
    }

    cached = { raw, value };
    return value;
  };

  return {
    get: read,
    set: (value) => {
      try {
        localStorage.setItem(key, JSON.stringify(value));
      } catch {
        // Not remembering is harmless; the state still changes for this page.
      }
      cached = { raw: JSON.stringify(value), value };
      listeners.forEach((listener) => listener());
    },
    subscribe: (listener) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  };
}

export function useStoredState<T>(state: StoredState<T>): [T, (value: T) => void] {
  return [useSyncExternalStore(state.subscribe, state.get, state.get), state.set];
}

export interface PinnedStack {
  environmentId: string;
  name: string;
}

/** At most this many stacks are pinned; pinning another drops the oldest. */
export const MAX_PINNED_STACKS = 10;

function parsePinned(raw: unknown): PinnedStack[] | undefined {
  if (!Array.isArray(raw)) {
    return undefined;
  }

  return raw
    .filter((p): p is PinnedStack => typeof p?.environmentId === "string" && typeof p?.name === "string")
    .slice(0, MAX_PINNED_STACKS);
}

const bool = (raw: unknown) => (typeof raw === "boolean" ? raw : undefined);

export const pinnedStacksState = storedState("cf-pinned-stacks", parsePinned, []);
export const adminOpenState = storedState("cf-admin-open", bool, true);
export const sidebarRailState = storedState("cf-sidebar-rail", bool, false);

export function isPinned(pinned: readonly PinnedStack[], stack: PinnedStack): boolean {
  return pinned.some((p) => p.environmentId === stack.environmentId && p.name === stack.name);
}

/** Pins a stack at the end of the list, or unpins it. */
export function togglePinned(pinned: readonly PinnedStack[], stack: PinnedStack): PinnedStack[] {
  if (isPinned(pinned, stack)) {
    return pinned.filter((p) => !(p.environmentId === stack.environmentId && p.name === stack.name));
  }

  return [...pinned, { environmentId: stack.environmentId, name: stack.name }].slice(-MAX_PINNED_STACKS);
}
