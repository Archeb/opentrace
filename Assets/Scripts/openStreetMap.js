(function () {
	const previousOpentrace = window.opentrace;
	if (previousOpentrace && previousOpentrace.map && previousOpentrace.mapClickHandler) {
		previousOpentrace.map.off("click", previousOpentrace.mapClickHandler);
	}

	function formatText(value) {
		return value != null ? String(value) : "";
	}

	function parseCoordinates(hop) {
		if (!hop) return null;
		const lat = parseFloat(hop.Latitude);
		const lng = parseFloat(hop.Longitude);
		const isValid =
			Number.isFinite(lat) &&
			Number.isFinite(lng) &&
			!(lat === 0 && lng === 0) &&
			lat >= -90 &&
			lat <= 90 &&
			lng >= -180 &&
			lng <= 180;
		if (!isValid) {
			return null;
		}
		return { lat: lat, lng: lng };
	}

	function getHopGeoMeta(hop) {
		if (!hop) return { country: "", isCountryOnly: false };

		if (typeof hop.Country === "string" && typeof hop.IsCountryOnly === "boolean") {
			const country = hop.Country.trim().toLowerCase();
			if (country || !formatText(hop.Geolocation).trim()) {
				return {
					country: country,
					isCountryOnly: hop.IsCountryOnly
				};
			}
		}

		const parts = formatText(hop.Geolocation).trim().split(/\s+/).filter(Boolean);
		return {
			country: parts.length > 0 ? parts[0].toLowerCase() : "",
			isCountryOnly: parts.length === 1
		};
	}

	function collectVisibleHops(hops) {
		const located = [];
		for (let i = 0; i < hops.length; i++) {
			const h = hops[i];
			if (!h) continue;

			const coords = parseCoordinates(h);
			if (!coords) continue;

			const meta = getHopGeoMeta(h);
			located.push({
				hopIndex: i,
				hop: h,
				coords: coords,
				country: meta.country,
				isCountryOnly: meta.isCountryOnly
			});
		}

		const visible = [];
		for (let idx = 0; idx < located.length; idx++) {
			const cur = located[idx];
			if (cur.isCountryOnly && cur.country) {
				let prev = null;
				for (let j = idx - 1; j >= 0; j--) {
					if (located[j].isCountryOnly && located[j].country === cur.country) continue;
					prev = located[j];
					break;
				}

				let next = null;
				for (let j = idx + 1; j < located.length; j++) {
					if (located[j].isCountryOnly && located[j].country === cur.country) continue;
					next = located[j];
					break;
				}

				const prevSameCountryFine = prev !== null && prev.country === cur.country && !prev.isCountryOnly;
				const nextSameCountryFine = next !== null && next.country === cur.country && !next.isCountryOnly;
				if (prevSameCountryFine || nextSameCountryFine) {
					continue;
				}
			}

			visible.push(cur);
		}

		return visible;
	}

	function formatHopRanges(entries) {
		const numericNos = [];
		const fallbackNos = [];
		for (let i = 0; i < entries.length; i++) {
			const rawNo = formatText(entries[i].hop.No).trim();
			const parsed = parseInt(rawNo, 10);
			if (Number.isFinite(parsed) && String(parsed) === rawNo) {
				if (numericNos.indexOf(parsed) === -1) {
					numericNos.push(parsed);
				}
			} else if (rawNo) {
				fallbackNos.push("#" + rawNo);
			}
		}

		numericNos.sort((a, b) => a - b);
		const parts = [];
		let i = 0;
		while (i < numericNos.length) {
			const start = numericNos[i];
			let end = start;
			while (i + 1 < numericNos.length && numericNos[i + 1] === end + 1) {
				i++;
				end = numericNos[i];
			}
			parts.push(start === end ? "#" + start : "#" + start + "-#" + end);
			i++;
		}

		return parts.concat(fallbackNos).join(", ");
	}

	function getCoordKey(lat, lng) {
		return lat.toFixed(5) + "," + lng.toFixed(5);
	}

	function populateHopTable(table, hop) {
		while (table.firstChild) {
			table.removeChild(table.firstChild);
		}

		const rows = [
			{ key: "ip", label: "IP #" + formatText(hop.No), value: formatText(hop.IP) },
			{ key: "time", label: "Time", value: formatText(hop.Time) },
			{ key: "geo", label: "Geo", value: formatText(hop.Geolocation) },
			{ key: "org", label: "Org", value: formatText(hop.Organization) },
			{ key: "as", label: "AS", value: formatText(hop.AS) }
		];

		let timeCell = null;
		for (let i = 0; i < rows.length; i++) {
			const rowData = rows[i];
			const tr = document.createElement("tr");

			const labelCell = document.createElement("td");
			labelCell.textContent = rowData.label;

			const valueCell = document.createElement("td");
			valueCell.textContent = rowData.value;

			if (rowData.key === "time") {
				timeCell = valueCell;
			}

			tr.appendChild(labelCell);
			tr.appendChild(valueCell);
			table.appendChild(tr);
		}

		return timeCell;
	}

	function createPopupElement(entries, activeIndex, callbacks) {
		const selectedIndex = Math.max(0, Math.min(entries.length - 1, activeIndex));
		const popupElement = document.createElement("div");
		popupElement.id = "opentracePopup";
		popupElement.style.cssText =
			"position: absolute; bottom: 10px; left: 10px; max-width: 340px; max-width: min(340px, calc(100% - 20px)); max-height: calc(100% - 20px); display: flex; flex-direction: column; overflow: hidden; box-sizing: border-box; padding: 6px 26px 6px 8px; background-color: rgba(255,255,255,0.9); color: #222; border: 1px solid #ccc; border-radius: 5px; z-index: 9999;";

		popupElement.addEventListener("click", (e) => {
			e.stopPropagation();
		});

		const styleElement = document.createElement("style");
		styleElement.textContent =
			"#opentracePopup .close-button { position: absolute; right: 4px; top: 2px; width: 20px; height: 20px; line-height: 20px; text-align: center; font-size: 16px; border: none; background: transparent; color: inherit; padding: 0; margin: 0; cursor: pointer; user-select: none; }\n" +
			"#opentracePopup .popup-body { flex: 1 1 auto; overflow-y: auto; overflow-x: hidden; min-height: 0; }\n" +
			"#opentracePopup table { width: 100%; border-collapse: collapse; }\n" +
			"#opentracePopup td { vertical-align: top; }\n" +
			"#opentracePopup td:first-child { font-weight: bold; padding-right: 6px; white-space: nowrap; }\n" +
			"#opentracePopup td:last-child { overflow-wrap: anywhere; word-break: break-word; }\n" +
			"#opentracePopup .hop-group-header { font-weight: bold; font-size: 12px; margin-bottom: 4px; overflow-wrap: anywhere; word-break: break-word; }\n" +
			"#opentracePopup .hop-pills { display: flex; flex-wrap: wrap; gap: 4px; margin-bottom: 6px; }\n" +
			"#opentracePopup .hop-pill { border: 1px solid #bbb; background: #f5f5f5; color: #222; border-radius: 3px; padding: 1px 5px; font-size: 11px; cursor: pointer; }\n" +
			"#opentracePopup .hop-pill.active { border-color: #2E7BC7; background: #2E7BC7; color: #fff; }";
		popupElement.appendChild(styleElement);

		const closeButton = document.createElement("button");
		closeButton.type = "button";
		closeButton.className = "close-button";
		closeButton.setAttribute("aria-label", "Close");
		closeButton.textContent = "×";
		closeButton.addEventListener("click", (e) => {
			e.stopPropagation();
			if (callbacks && typeof callbacks.onClose === "function") {
				callbacks.onClose();
			} else {
				popupElement.remove();
			}
		});
		popupElement.appendChild(closeButton);

		const body = document.createElement("div");
		body.className = "popup-body";

		const table = document.createElement("table");
		const resolveHop = (entry) => {
			if (callbacks && typeof callbacks.getHop === "function") {
				const latest = callbacks.getHop(entry.hopIndex);
				if (latest) return latest;
			}
			return entry.hop;
		};

		const selectEntry = (entryIdx) => {
			const entry = entries[entryIdx];
			const timeCell = populateHopTable(table, resolveHop(entry));
			if (callbacks && typeof callbacks.onActiveHopChange === "function") {
				callbacks.onActiveHopChange(entry.hopIndex, timeCell);
			}
		};

		if (entries.length > 1) {
			const header = document.createElement("div");
			header.className = "hop-group-header";
			header.textContent = "Hops " + formatHopRanges(entries);
			body.appendChild(header);

			const pillContainer = document.createElement("div");
			pillContainer.className = "hop-pills";
			const buttons = [];

			for (let i = 0; i < entries.length; i++) {
				const btn = document.createElement("button");
				btn.type = "button";
				btn.className = i === selectedIndex ? "hop-pill active" : "hop-pill";
				btn.textContent = "#" + formatText(entries[i].hop.No);
				const entryIdx = i;
				btn.addEventListener("click", (e) => {
					e.stopPropagation();
					for (let k = 0; k < buttons.length; k++) {
						buttons[k].className = k === entryIdx ? "hop-pill active" : "hop-pill";
					}
					selectEntry(entryIdx);
				});
				buttons.push(btn);
				pillContainer.appendChild(btn);
			}

			body.appendChild(pillContainer);
		}

		selectEntry(selectedIndex);
		body.appendChild(table);
		popupElement.appendChild(body);
		return popupElement;
	}

	function closePopup(state) {
		const existingPopup = document.getElementById("opentracePopup");
		if (existingPopup) {
			existingPopup.remove();
		}

		state.popupPinned = false;
		state.activePopupIsGroup = false;
		state.activePopupHopIndex = null;
		state.activePopupTimeCell = null;
	}

	function bindMapClickHandler(state) {
		if (!state.map || state.mapClickHandler) return;

		state.mapClickHandler = () => {
			if (state._suppressNextMapClick) return;
			if (state.popupPinned) {
				closePopup(state);
			}
		};
		state.map.on("click", state.mapClickHandler);
	}

	function reconcileActivePopup(state, markerGroups) {
		if (!document.getElementById("opentracePopup") || state.activePopupHopIndex === null) {
			return;
		}

		const targetHopIndex = state.activePopupHopIndex;
		const wasPinned = Boolean(state.popupPinned);
		const wasGroup = Boolean(state.activePopupIsGroup);

		if (wasGroup) {
			for (let i = 0; i < markerGroups.length; i++) {
				const entries = markerGroups[i].entries;
				for (let j = 0; j < entries.length; j++) {
					if (entries[j].hopIndex === targetHopIndex) {
						state.showGroupPopup(entries, j, wasPinned, true);
						return;
					}
				}
			}
			closePopup(state);
			return;
		}

		const latestHop = state.Hops[targetHopIndex];
		if (latestHop && parseCoordinates(latestHop)) {
			state.showGroupPopup([{ hopIndex: targetHopIndex, hop: latestHop }], 0, wasPinned, false);
		} else {
			closePopup(state);
		}
	}

	window.opentrace = {
		Hops: [],
		visibleHopIndexes: {},
		adjustedCoords: [],
		map: null,
		markers: [],
		polyline: null,
		hideMapPopup: false,
		popupPinned: false,
		activePopupIsGroup: false,
		activePopupHopIndex: null,
		activePopupTimeCell: null,
		mapClickHandler: null,
		_suppressNextMapClick: false,

		reset: function (hideMapPopup = false, darkMode = false) {
			// 根据 darkMode 切换主题
			if (darkMode) {
				document.documentElement.setAttribute("data-theme", "dark");
			} else {
				document.documentElement.removeAttribute("data-theme");
			}

			// 使用 HTML 中预先初始化的地图实例
			if (!this.map) {
				this.map = window.osmMapInstance;
			}
			bindMapClickHandler(this);

			// 清除现有标记和折线（通过引用）
			if (this.markers && this.markers.length > 0) {
				this.markers.forEach(marker => {
					if (this.map && marker) {
						this.map.removeLayer(marker);
					}
				});
			}
			this.markers = [];

			if (this.polyline && this.map) {
				this.map.removeLayer(this.polyline);
				this.polyline = null;
			}

			// 额外的清理：遍历地图上的所有图层，删除非 TileLayer 的图层
			// 这可以处理脚本重新加载后 opentrace 对象被重置，但地图上仍有旧图层的情况
			if (this.map) {
				this.map.eachLayer((layer) => {
					// 保留 TileLayer，删除其他所有图层（如标记、折线等）
					if (!(layer instanceof L.TileLayer)) {
						this.map.removeLayer(layer);
					}
				});
			}

			this.Hops = [];
			this.visibleHopIndexes = {};
			this.adjustedCoords = [];
			this.hideMapPopup = hideMapPopup;
			closePopup(this);

			console.log("OpenTrace reset completed, map:", this.map);
		},

		updateHop: function (hop, hopNo = undefined) {
			// 确保地图已初始化
			if (!this.map) {
				this.map = window.osmMapInstance;
			}
			bindMapClickHandler(this);

			// Parse the JSON string into an object
			const hopData = JSON.parse(hop);
			console.log("updateHop called:", hopData);

			// 清除现有标记和折线
			if (this.markers && this.markers.length > 0) {
				this.markers.forEach(marker => {
					if (this.map && marker) {
						this.map.removeLayer(marker);
					}
				});
			}
			this.markers = [];

			if (this.polyline && this.map) {
				this.map.removeLayer(this.polyline);
				this.polyline = null;
			}

			if (hopNo !== undefined) {
				// Update the existing hop if hopNo is provided
				this.Hops[hopNo] = hopData;
			} else {
				// Add the new hop to the list of hops
				this.Hops.push(hopData);
			}

			const visibleHops = collectVisibleHops(this.Hops);
			this.visibleHopIndexes = {};
			this.adjustedCoords = [];

			const path = [];
			const markerGroups = [];
			const groupByKey = {};
			let adjustedLng = 0; // 用于跟踪调整后的经度，处理跨子午线的情况
			let lastPathKey = null;

			for (let i = 0; i < visibleHops.length; i++) {
				const entry = visibleHops[i];
				this.visibleHopIndexes[entry.hopIndex] = true;

				const lat = entry.coords.lat;
				let lng = entry.coords.lng;

				// 处理跨 180 度子午线的最短路径
				// 当经度差值超过 180 度时，调整经度以走最短路径（例如跨太平洋而非绕道欧洲）
				if (path.length > 0) {
					const prevLng = adjustedLng;
					lng -= Math.round((lng - prevLng) / 360) * 360;
				}
				adjustedLng = lng;

				const latLng = [lat, lng];
				this.adjustedCoords[entry.hopIndex] = latLng;

				const key = getCoordKey(lat, lng);
				if (key !== lastPathKey) {
					path.push(latLng);
					lastPathKey = key;
				}

				if (!groupByKey[key]) {
					const group = { latLng: latLng, entries: [] };
					groupByKey[key] = group;
					markerGroups.push(group);
				}
				groupByKey[key].entries.push(entry);
			}

			if (!this.map) return;

			// Add the polyline before circleMarkers so it stays behind markers
			// and never intercepts pointer events at marker centers.
			if (path.length > 0) {
				this.polyline = L.polyline(path, {
					color: "#4A90D9",
					opacity: 0.85,
					weight: 3,
					interactive: false
				}).addTo(this.map);
				console.log("Added polyline with points:", path.length);
			}

			for (let i = 0; i < markerGroups.length; i++) {
				const group = markerGroups[i];
				// 使用 circleMarker 创建圆形标记
				const marker = L.circleMarker(group.latLng, {
					radius: 8,
					fillColor: "#5BA0E8",
					color: "#2E7BC7",
					weight: 2,
					opacity: 1,
					fillOpacity: 0.9
				}).addTo(this.map);

				const latestHop = group.entries[group.entries.length - 1].hop;
				const tooltipContent = document.createElement("span");
				tooltipContent.textContent = formatHopRanges(group.entries) + ": " + formatText(latestHop.Geolocation).trim();
				marker.bindTooltip(tooltipContent);

				marker.on("click", (e) => {
					if (e && L && L.DomEvent) {
						L.DomEvent.stopPropagation(e);
					}
					this._suppressNextMapClick = true;
					setTimeout(() => {
						this._suppressNextMapClick = false;
					}, 0);
					this.showGroupPopup(group.entries, group.entries.length - 1, true);
				});

				marker.on("mouseover", () => {
					if (!this.popupPinned) {
						this.showGroupPopup(group.entries, group.entries.length - 1, false);
					}
				});
				this.markers.push(marker);

				console.log("Added marker at:", group.latLng);
			}

			if (path.length > 1) {
				// Fit the map to the bounds of the path
				const bounds = L.latLngBounds(path);
				this.map.fitBounds(bounds, { padding: [20, 20] });
			} else if (path.length === 1) {
				this.map.setView(path[0], 8);
			}

			reconcileActivePopup(this, markerGroups);
		},

		updateHopTime: function (hopNo, time) {
			const hop = this.Hops[hopNo];
			if (!hop) return;

			const formattedTime = formatText(time);
			hop.Time = formattedTime;

			if (
				this.activePopupHopIndex !== null &&
				this.activePopupHopIndex === hopNo &&
				this.activePopupTimeCell &&
				this.activePopupTimeCell.isConnected
			) {
				this.activePopupTimeCell.textContent = formattedTime;
			}
		},

		focusHop: function (hopNo) {
			if (!this.map) {
				this.map = window.osmMapInstance;
			}

			const hop = this.Hops[hopNo];
			if (hop == null) return;

			const coords = parseCoordinates(hop);
			if (!coords) return;

			this.showPopup(hopNo);

			if (!this.visibleHopIndexes[hopNo]) return;

			const adjusted = this.adjustedCoords[hopNo];
			if (adjusted && Number.isFinite(adjusted[0]) && Number.isFinite(adjusted[1])) {
				if (this.map) {
					this.map.setView(adjusted, 8);
				}
				return;
			}

			if (this.map) {
				this.map.setView([coords.lat, coords.lng], 8);
			}
		},

		showPopup: function (hopNo) {
			const hop = this.Hops[hopNo];
			if (hop == null) return;
			this.showGroupPopup([{ hopIndex: hopNo, hop: hop }], 0, false, false);
		},

		showGroupPopup: function (entries, activeIndex, pinned = false, isGroup = true) {
			if (!entries || entries.length === 0) return;

			closePopup(this);
			if (this.hideMapPopup == true) return;

			this.popupPinned = Boolean(pinned);
			this.activePopupIsGroup = Boolean(isGroup);

			// 创建左下角的悬浮提示
			const popupElement = createPopupElement(entries, activeIndex, {
				getHop: (hopIndex) => this.Hops[hopIndex],
				onActiveHopChange: (hopIndex, timeCell) => {
					this.activePopupHopIndex = hopIndex;
					this.activePopupTimeCell = timeCell;
				},
				onClose: () => {
					closePopup(this);
				}
			});
			document.body.appendChild(popupElement);
		},
	};
})();
