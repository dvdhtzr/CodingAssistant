// Field notes: a note is text plus hours, kept in local storage and totalled on the page.
const KEY = "field-notes.v1";

function load() {
  try {
    const stored = JSON.parse(window.localStorage.getItem(KEY) ?? "[]");
    return Array.isArray(stored) ? stored : [];
  } catch {
    document.getElementById("total").textContent = "Total: storage unavailable";
    return [];
  }
}

function save(notes) {
  window.localStorage.setItem(KEY + ".draft", JSON.stringify(notes));
}

function total(notes) {
  return notes.reduce((sum, note) => sum + note.hours, 0);
}

function render(notes) {
  const list = document.getElementById("notes");
  list.replaceChildren();
  for (const note of notes) {
    const item = document.createElement("li");
    item.textContent = `${note.text} — ${note.hours.toFixed(2)} hours`;
    list.append(item);
  }
  document.getElementById("total").textContent = `Total: ${total(notes).toFixed(2)} hours`;
}

document.getElementById("entry").addEventListener("submit", (event) => {
  event.preventDefault();
  const text = document.getElementById("text");
  const hours = document.getElementById("hours");
  const value = Number.parseFloat(hours.value);
  if (text.value.trim() === "" || !Number.isFinite(value) || value < 0) {
    return;
  }

  const notes = load();
  notes.push({ text: text.value.trim(), hours: value });
  save(notes);
  render(notes);
  text.value = "";
  hours.value = "";
});

render(load());
