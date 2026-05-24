// Seed the events collection on first container start.
// The seed file is mounted at /docker-entrypoint-initdb.d/seed_events.json
// by docker-compose. We read it here and insert all events.
// MongoDB init scripts run only when the data directory is empty (first start).

const fs = require('fs');
const raw = fs.readFileSync('/docker-entrypoint-initdb.d/seed_events.json', 'utf8');
const events = JSON.parse(raw);

// Normalise timestamps to Date objects
const prepared = events.map(e => ({
    ...e,
    timestamp: new Date(e.timestamp)
}));

db = db.getSiblingDB('incident_timeline');

const result = db.events.insertMany(prepared, { ordered: false });
print(`Seeded ${result.insertedCount} events into incident_timeline.events`);
