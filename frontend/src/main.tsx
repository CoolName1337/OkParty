import React, { useEffect, useState } from "react";
import ReactDOM from "react-dom/client";
import App from "./App";
import { LocalizedTree } from "./i18n";
import "./style.css";

function AppRoot() {
  const [locale,setLocale]=useState<"ru"|"en">(()=>{const saved=localStorage.getItem("okparty-locale");if(saved==="ru"||saved==="en")return saved;return navigator.language.toLowerCase().startsWith("ru")?"ru":"en";});
  useEffect(()=>{const sync=()=>{const saved=localStorage.getItem("okparty-locale");setLocale(saved==="ru"||saved==="en"?saved:"en");};window.addEventListener("okparty-locale-change",sync);return()=>window.removeEventListener("okparty-locale-change",sync);},[]);
  return <LocalizedTree locale={locale}><App /></LocalizedTree>;
}

ReactDOM.createRoot(document.getElementById("root")!).render(
  <React.StrictMode><AppRoot /></React.StrictMode>
);
