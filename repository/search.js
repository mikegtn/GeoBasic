// Filters the module list with the same rules as geobasic search-module: text with * or ? must match the
// whole name, and other text matches any name that contains it.
const form = document.getElementById('search');
const field = document.getElementById('name');
const list = document.getElementById('modules');
const none = document.getElementById('none');

function matcher(text) {
  const pattern = text.replace(/[.+^${}()|[\]\\]/g, '\\$&').replace(/\*/g, '.*').replace(/\?/g, '.');
  return new RegExp(/[*?]/.test(text) ? `^${pattern}$` : pattern, 'iu');
}

function filter() {
  const matches = matcher(field.value.trim());
  let shown = 0;
  for (const row of list.children) {
    row.hidden = !matches.test(row.querySelector('a').textContent);
    shown += row.hidden ? 0 : 1;
  }
  none.hidden = shown !== 0;
}

form.addEventListener('submit', event => event.preventDefault());
if (list) {
  field.value = new URLSearchParams(location.search).get('name') ?? field.value;
  field.addEventListener('input', filter);
  filter();
}
