'use strict';
const byId = id => document.getElementById(id);
const earlier = JSON.parse(localStorage.getItem('bills') || '[]');

function showEarlier() {
  byId('earlier').replaceChildren(...earlier.map(text => {
    const item = document.createElement('li');
    item.textContent = text;
    return item;
  }));
}

function show(tip, total, each) {
  byId('tip-amount').textContent = tip.toFixed(2);
  byId('total').textContent = total.toFixed(2);
  byId('per-person').textContent = each.toFixed(2);
}

byId('bill-form').addEventListener('submit', event => {
  event.preventDefault();
  const bill = Number(byId('bill').value);
  const people = Number(byId('people').value);
  if (byId('bill').value === '' || bill < 0 || !Number.isInteger(people) || people < 1) {
    byId('message').textContent = 'Enter a bill and at least one person.';
    return;
  }
  byId('message').textContent = '';
  const tip = bill * Number(byId('tip').value) / 100;
  const total = byId('round').checked ? Math.ceil(bill + tip) : bill + tip;
  show(tip, total, total / people);
  earlier.unshift('Paid ' + total.toFixed(2));
  localStorage.setItem('bills', JSON.stringify(earlier));
  showEarlier();
});

byId('clear').addEventListener('click', () => {
  byId('bill').value = '';
  show(0, 0, 0);
});

showEarlier();
