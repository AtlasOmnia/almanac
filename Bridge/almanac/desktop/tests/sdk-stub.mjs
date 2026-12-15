// Minimal stand-in for @hermes/plugin-sdk, enough to render the Almanac panel in jsdom.
import React from 'react';
import { jsx, jsxs } from 'react/jsx-runtime';

export const ROUTES_AREA = 'routes';
export const SIDEBAR_NAV_AREA = 'nav';
let version = 0;
const listeners = new Set();
export function useQueryClient() {
  return { invalidateQueries: () => { version++; listeners.forEach(l => l()); } };
}
export function useQuery({ queryKey, queryFn, enabled = true }) {
  const [, force] = React.useReducer(x => x + 1, 0);
  const [state, setState] = React.useState({ isLoading: enabled, data: undefined, error: null });
  const key = JSON.stringify(queryKey);
  React.useEffect(() => { const l = () => force(); listeners.add(l); return () => listeners.delete(l); }, []);
  React.useEffect(() => {
    if (!enabled) { setState({ isLoading: false }); return; }
    let live = true;
    Promise.resolve().then(queryFn).then(d => live && setState({ data: d, isLoading: false, dataUpdatedAt: Date.now() }),
      e => live && setState({ error: e, isError: true, isLoading: false }));
    return () => { live = false; };
  }, [key, enabled, version]);
  return { ...state, isFetching: false };
}
const el = tag => ({ children, className, onClick, disabled, title, ...rest }) =>
  jsx(tag, { className, onClick, disabled, title, 'aria-label': rest['aria-label'], children });
export const Button = el('button');
export const Badge = el('span');
export const Separator = () => jsx('hr', {});
export const GlyphSpinner = ({ ariaLabel }) => jsx('span', { role: 'status', children: ariaLabel });
export const EmptyState = ({ title, description }) => jsxs('div', { className: 'empty', children: [title, ' ', description] });
export const ErrorState = ({ title, description }) => jsxs('div', { className: 'error', children: [title, ' ', description] });
export const Codicon = ({ name }) => jsx('i', { 'data-icon': name });
export const Input = props => jsx('input', props);
export const Textarea = props => jsx('textarea', props);
export const Checkbox = props => jsx('input', { type: 'checkbox', ...props });
export const Select = el('div'); export const SelectContent = el('div'); export const SelectItem = el('div');
export const SelectTrigger = el('div'); export const SelectValue = el('span');
export const Dialog = ({ children }) => jsx('div', { className: 'dialog', children });
export const DialogContent = el('div'); export const DialogHeader = el('div'); export const DialogTitle = el('h3'); export const DialogFooter = el('div');
export function ConfirmDialog({ title, description, confirmLabel, onConfirm, onClose }) {
  return jsxs('div', { className: 'confirm', children: [
    jsx('h3', { children: title }), jsx('p', { children: description }),
    jsx('button', { className: 'confirm-ok', onClick: async () => { try { await onConfirm(); onClose(); } catch {} }, children: confirmLabel }),
    jsx('button', { className: 'confirm-cancel', onClick: onClose, children: 'Cancel' })] });
}
