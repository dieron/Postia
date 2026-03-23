export function initPanelResize() {
  const layout = document.querySelector(".editor-layout");
  if (!layout) return;

  const dividerV = layout.querySelector(".pane-divider-v");
  const dividerH = layout.querySelector(".pane-divider-h");
  const paneLeft = layout.querySelector(".pane-left");
  const paneRight = layout.querySelector(".pane-right");

  if (dividerV && paneLeft) {
    dividerV.addEventListener("mousedown", (e) => {
      e.preventDefault();
      const startX = e.clientX;
      const startLeftWidth = paneLeft.getBoundingClientRect().width;
      const layoutWidth = layout.getBoundingClientRect().width;

      const onMove = (e) => {
        const newLeft = Math.max(
          200,
          Math.min(layoutWidth - 212, startLeftWidth + e.clientX - startX),
        );
        layout.style.gridTemplateColumns = `${newLeft}px 6px ${layoutWidth - newLeft - 6}px`;
      };
      const onUp = () => {
        document.removeEventListener("mousemove", onMove);
        document.removeEventListener("mouseup", onUp);
        document.body.style.cursor = "";
        document.body.style.userSelect = "";
      };
      document.body.style.cursor = "col-resize";
      document.body.style.userSelect = "none";
      document.addEventListener("mousemove", onMove);
      document.addEventListener("mouseup", onUp);
    });
  }

  if (dividerH && paneRight) {
    const topPane = paneRight.querySelector(".pane-top-right");
    dividerH.addEventListener("mousedown", (e) => {
      e.preventDefault();
      const startY = e.clientY;
      const startTopHeight = topPane.getBoundingClientRect().height;
      const paneRightHeight = paneRight.getBoundingClientRect().height;

      const onMove = (e) => {
        const newTop = Math.max(
          100,
          Math.min(paneRightHeight - 106, startTopHeight + e.clientY - startY),
        );
        paneRight.style.gridTemplateRows = `${newTop}px 6px ${paneRightHeight - newTop - 6}px`;
      };
      const onUp = () => {
        document.removeEventListener("mousemove", onMove);
        document.removeEventListener("mouseup", onUp);
        document.body.style.cursor = "";
        document.body.style.userSelect = "";
      };
      document.body.style.cursor = "row-resize";
      document.body.style.userSelect = "none";
      document.addEventListener("mousemove", onMove);
      document.addEventListener("mouseup", onUp);
    });
  }
}
