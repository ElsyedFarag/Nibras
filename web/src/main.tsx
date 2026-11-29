import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { App } from "./App";
import "./styles.css";
import { registerServiceWorker } from "./pwa";
import { initInstall } from "./install";

createRoot(document.getElementById("root")!).render(<StrictMode><App /></StrictMode>);

registerServiceWorker();
initInstall();
