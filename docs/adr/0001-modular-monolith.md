# ADR 0001: Start with a modular monolith

- Status: Accepted
- Date: 2026-12-18

## Context

The platform needs fast product iteration across rooms, realtime transport, identity, content, and multiple games. Starting with distributed services would add deployment, consistency, and observability costs before the domain boundaries are proven.

## Decision

Build one deployable backend with explicit modules and stable contracts. Keep game logic isolated from transport and persistence. Extract services only when scale, team ownership, or operational constraints provide measurable reasons.

## Consequences

- Simpler local development and deployment.
- Cross-module transactions remain possible but must be explicit and minimized.
- Module boundaries need dependency rules and architecture tests.
- A single process is not automatically horizontally scalable; distributed room ownership and durable coordination are later infrastructure work.
