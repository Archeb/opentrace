(function () {
	const previousOpentrace = window.opentrace;
	if (
		previousOpentrace &&
		previousOpentrace.mapClickHandler &&
		typeof map !== "undefined" &&
		map &&
		typeof map.removeEventListener === "function"
	) {
		try {
			map.removeEventListener("click", previousOpentrace.mapClickHandler);
		} catch (e) {}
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
			"position: absolute; top: 10px; left: 10px; max-width: 340px; max-width: min(340px, calc(100% - 20px)); max-height: calc(100% - 20px); display: flex; flex-direction: column; overflow: hidden; box-sizing: border-box; padding: 6px 26px 6px 8px; background-color: rgba(255,255,255,0.9); color: #222; border: 1px solid #ccc; border-radius: 5px; z-index: 9999;";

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
		if (
			state.mapClickHandler ||
			typeof map === "undefined" ||
			!map ||
			typeof map.addEventListener !== "function"
		) {
			return;
		}

		state.mapClickHandler = () => {
			if (state._suppressNextMapClick) return;
			if (state.popupPinned) {
				closePopup(state);
			}
		};
		map.addEventListener("click", state.mapClickHandler);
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
		hideMapPopup: false,
		popupPinned: false,
		activePopupIsGroup: false,
		activePopupHopIndex: null,
		activePopupTimeCell: null,
		mapClickHandler: null,
		_suppressNextMapClick: false,
		reset: function (hideMapPopup = false, darkMode = false) {
			this.Hops = [];
			this.visibleHopIndexes = {};
			this.hideMapPopup = hideMapPopup;
			closePopup(this);

			if (typeof map === "undefined" || !map) {
				return;
			}

			map.enableScrollWheelZoom(true); //滚轮
			map.clearOverlays(); //清除覆盖物
			bindMapClickHandler(this);
			if (darkMode) {
				map.setMapStyleV2({styleJson:[{featureType:"land",elementType:"geometry",stylers:{visibility:"on",color:"#091220ff"}},{featureType:"water",elementType:"geometry",stylers:{visibility:"on",color:"#113549ff"}},{featureType:"green",elementType:"geometry",stylers:{visibility:"on",color:"#0e1b30ff"}},{featureType:"building",elementType:"geometry",stylers:{visibility:"on"}},{featureType:"building",elementType:"geometry.topfill",stylers:{color:"#113549ff"}},{featureType:"building",elementType:"geometry.sidefill",stylers:{color:"#143e56ff"}},{featureType:"building",elementType:"geometry.stroke",stylers:{color:"#dadada00"}},{featureType:"subwaystation",elementType:"geometry",stylers:{visibility:"on",color:"#113549B2"}},{featureType:"education",elementType:"geometry",stylers:{visibility:"on",color:"#12223dff"}},{featureType:"medical",elementType:"geometry",stylers:{visibility:"on",color:"#12223dff"}},{featureType:"scenicspots",elementType:"geometry",stylers:{visibility:"on",color:"#12223dff"}},{featureType:"highway",elementType:"geometry",stylers:{visibility:"on",weight:4}},{featureType:"highway",elementType:"geometry.fill",stylers:{color:"#12223dff"}},{featureType:"highway",elementType:"geometry.stroke",stylers:{color:"#fed66900"}},{featureType:"highway",elementType:"labels",stylers:{visibility:"on"}},{featureType:"highway",elementType:"labels.text.fill",stylers:{color:"#12223dff"}},{featureType:"highway",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"highway",elementType:"labels.icon",stylers:{visibility:"on"}},{featureType:"arterial",elementType:"geometry",stylers:{visibility:"on",weight:2}},{featureType:"arterial",elementType:"geometry.fill",stylers:{color:"#12223dff"}},{featureType:"arterial",elementType:"geometry.stroke",stylers:{color:"#ffeebb00"}},{featureType:"arterial",elementType:"labels",stylers:{visibility:"on"}},{featureType:"arterial",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"arterial",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"local",elementType:"geometry",stylers:{visibility:"on",weight:1}},{featureType:"local",elementType:"geometry.fill",stylers:{color:"#12223dff"}},{featureType:"local",elementType:"geometry.stroke",stylers:{color:"#ffffff00"}},{featureType:"local",elementType:"labels",stylers:{visibility:"on"}},{featureType:"local",elementType:"labels.text.fill",stylers:{color:"#979c9aff"}},{featureType:"local",elementType:"labels.text.stroke",stylers:{color:"#ffffffff"}},{featureType:"railway",elementType:"geometry",stylers:{visibility:"off"}},{featureType:"subway",elementType:"geometry",stylers:{visibility:"off",weight:1}},{featureType:"subway",elementType:"geometry.fill",stylers:{color:"#d8d8d8ff"}},{featureType:"subway",elementType:"geometry.stroke",stylers:{color:"#ffffff00"}},{featureType:"subway",elementType:"labels",stylers:{visibility:"on"}},{featureType:"subway",elementType:"labels.text.fill",stylers:{color:"#979c9aff"}},{featureType:"subway",elementType:"labels.text.stroke",stylers:{color:"#ffffffff"}},{featureType:"continent",elementType:"labels",stylers:{visibility:"on"}},{featureType:"continent",elementType:"labels.icon",stylers:{visibility:"on"}},{featureType:"continent",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"continent",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"city",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"city",elementType:"labels",stylers:{visibility:"on"}},{featureType:"city",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"city",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"town",elementType:"labels.icon",stylers:{visibility:"on"}},{featureType:"town",elementType:"labels",stylers:{visibility:"off"}},{featureType:"town",elementType:"labels.text.fill",stylers:{color:"#454d50ff"}},{featureType:"town",elementType:"labels.text.stroke",stylers:{color:"#ffffffff"}},{featureType:"road",elementType:"geometry.fill",stylers:{color:"#12223dff"}},{featureType:"poilabel",elementType:"labels",stylers:{visibility:"on"}},{featureType:"districtlabel",elementType:"labels",stylers:{visibility:"off"}},{featureType:"road",elementType:"geometry",stylers:{visibility:"on"}},{featureType:"road",elementType:"labels",stylers:{visibility:"off"}},{featureType:"road",elementType:"geometry.stroke",stylers:{color:"#ffffff00"}},{featureType:"district",elementType:"labels",stylers:{visibility:"on"}},{featureType:"poilabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"poilabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"poilabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"manmade",elementType:"geometry",stylers:{color:"#12223dff"}},{featureType:"districtlabel",elementType:"labels.text.stroke",stylers:{color:"#ffffffff"}},{featureType:"entertainment",elementType:"geometry",stylers:{color:"#12223dff"}},{featureType:"shopping",elementType:"geometry",stylers:{color:"#12223dff"}},{featureType:"nationalway",stylers:{curZoomRegionId:"0",curZoomRegion:"6,10",level:"6"}},{featureType:"nationalway",stylers:{curZoomRegionId:"0",curZoomRegion:"6,10",level:"7"}},{featureType:"nationalway",stylers:{curZoomRegionId:"0",curZoomRegion:"6,10",level:"8"}},{featureType:"nationalway",stylers:{curZoomRegionId:"0",curZoomRegion:"6,10",level:"9"}},{featureType:"nationalway",stylers:{curZoomRegionId:"0",curZoomRegion:"6,10",level:"10"}},{featureType:"nationalway",elementType:"geometry",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,10",level:"6"}},{featureType:"nationalway",elementType:"geometry",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,10",level:"7"}},{featureType:"nationalway",elementType:"geometry",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,10",level:"8"}},{featureType:"nationalway",elementType:"geometry",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,10",level:"9"}},{featureType:"nationalway",elementType:"geometry",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,10",level:"10"}},{featureType:"nationalway",elementType:"labels",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,10",level:"6"}},{featureType:"nationalway",elementType:"labels",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,10",level:"7"}},{featureType:"nationalway",elementType:"labels",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,10",level:"8"}},{featureType:"nationalway",elementType:"labels",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,10",level:"9"}},{featureType:"nationalway",elementType:"labels",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,10",level:"10"}},{featureType:"cityhighway",stylers:{curZoomRegionId:"0",curZoomRegion:"6,9",level:"6"}},{featureType:"cityhighway",stylers:{curZoomRegionId:"0",curZoomRegion:"6,9",level:"7"}},{featureType:"cityhighway",stylers:{curZoomRegionId:"0",curZoomRegion:"6,9",level:"8"}},{featureType:"cityhighway",stylers:{curZoomRegionId:"0",curZoomRegion:"6,9",level:"9"}},{featureType:"cityhighway",elementType:"geometry",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,9",level:"6"}},{featureType:"cityhighway",elementType:"geometry",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,9",level:"7"}},{featureType:"cityhighway",elementType:"geometry",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,9",level:"8"}},{featureType:"cityhighway",elementType:"geometry",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,9",level:"9"}},{featureType:"cityhighway",elementType:"labels",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,9",level:"6"}},{featureType:"cityhighway",elementType:"labels",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,9",level:"7"}},{featureType:"cityhighway",elementType:"labels",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,9",level:"8"}},{featureType:"cityhighway",elementType:"labels",stylers:{visibility:"off",curZoomRegionId:"0",curZoomRegion:"6,9",level:"9"}},{featureType:"subwaylabel",elementType:"labels",stylers:{visibility:"off"}},{featureType:"subwaylabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"tertiarywaysign",elementType:"labels",stylers:{visibility:"off"}},{featureType:"tertiarywaysign",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"provincialwaysign",elementType:"labels",stylers:{visibility:"off"}},{featureType:"provincialwaysign",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"nationalwaysign",elementType:"labels",stylers:{visibility:"off"}},{featureType:"nationalwaysign",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"highwaysign",elementType:"labels",stylers:{visibility:"off"}},{featureType:"highwaysign",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"village",elementType:"labels",stylers:{visibility:"off"}},{featureType:"district",elementType:"labels.text",stylers:{fontsize:20}},{featureType:"district",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"district",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"country",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"country",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"water",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"water",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"cityhighway",elementType:"geometry.fill",stylers:{color:"#12223dff"}},{featureType:"cityhighway",elementType:"geometry.stroke",stylers:{color:"#ffffff00"}},{featureType:"tertiaryway",elementType:"geometry.fill",stylers:{color:"#12223dff"}},{featureType:"tertiaryway",elementType:"geometry.stroke",stylers:{color:"#ffffff10"}},{featureType:"provincialway",elementType:"geometry.fill",stylers:{color:"#12223dff"}},{featureType:"provincialway",elementType:"geometry.stroke",stylers:{color:"#ffffff00"}},{featureType:"nationalway",elementType:"geometry.fill",stylers:{color:"#12223dff"}},{featureType:"nationalway",elementType:"geometry.stroke",stylers:{color:"#ffffff00"}},{featureType:"highway",elementType:"labels.text",stylers:{fontsize:20}},{featureType:"nationalway",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"nationalway",elementType:"labels.text.fill",stylers:{color:"#12223dff"}},{featureType:"nationalway",elementType:"labels.text",stylers:{fontsize:20}},{featureType:"provincialway",elementType:"labels.text.fill",stylers:{color:"#12223dff"}},{featureType:"provincialway",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"provincialway",elementType:"labels.text",stylers:{fontsize:20}},{featureType:"cityhighway",elementType:"labels.text.fill",stylers:{color:"#12223dff"}},{featureType:"cityhighway",elementType:"labels.text",stylers:{fontsize:20}},{featureType:"cityhighway",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"estate",elementType:"geometry",stylers:{color:"#12223dff"}},{featureType:"tertiaryway",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"tertiaryway",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"fourlevelway",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"fourlevelway",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"scenicspotsway",elementType:"geometry.fill",stylers:{color:"#12223dff"}},{featureType:"scenicspotsway",elementType:"geometry.stroke",stylers:{color:"#ffffff00"}},{featureType:"universityway",elementType:"geometry.fill",stylers:{color:"#12223dff"}},{featureType:"universityway",elementType:"geometry.stroke",stylers:{color:"#ffffff00"}},{featureType:"vacationway",elementType:"geometry.fill",stylers:{color:"#12223dff"}},{featureType:"vacationway",elementType:"geometry.stroke",stylers:{color:"#ffffff00"}},{featureType:"fourlevelway",elementType:"geometry",stylers:{visibility:"on"}},{featureType:"fourlevelway",elementType:"geometry.fill",stylers:{color:"#12223dff"}},{featureType:"fourlevelway",elementType:"geometry.stroke",stylers:{color:"#ffffff00"}},{featureType:"transportationlabel",elementType:"labels",stylers:{visibility:"on"}},{featureType:"transportationlabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"transportationlabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"transportationlabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"educationlabel",elementType:"labels",stylers:{visibility:"on"}},{featureType:"educationlabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"educationlabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"educationlabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"transportation",elementType:"geometry",stylers:{color:"#113549ff"}},{featureType:"airportlabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"airportlabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"scenicspotslabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"scenicspotslabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"medicallabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"medicallabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"medicallabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"scenicspotslabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"airportlabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"entertainmentlabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"entertainmentlabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"entertainmentlabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"estatelabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"estatelabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"estatelabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"businesstowerlabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"businesstowerlabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"businesstowerlabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"companylabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"companylabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"companylabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"governmentlabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"governmentlabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"governmentlabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"restaurantlabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"restaurantlabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"restaurantlabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"hotellabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"hotellabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"hotellabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"shoppinglabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"shoppinglabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"shoppinglabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"lifeservicelabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"lifeservicelabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"lifeservicelabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"carservicelabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"carservicelabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"carservicelabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"financelabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"financelabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"financelabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"otherlabel",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"otherlabel",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"otherlabel",elementType:"labels.icon",stylers:{visibility:"off"}},{featureType:"manmade",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"manmade",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"transportation",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"transportation",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"education",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"education",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"medical",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"medical",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}},{featureType:"scenicspots",elementType:"labels.text.fill",stylers:{color:"#2dc4bbff"}},{featureType:"scenicspots",elementType:"labels.text.stroke",stylers:{color:"#ffffff00"}}],customEditor:!0,version:"v3"});
			} else {
				map.setMapStyleV2({ styleJson: [] });
			}
		},

		updateHop: function (hop, hopNo = undefined) {
			const hopData = JSON.parse(hop);
			console.log(hop);

			if (hopNo !== undefined) {
				// Update the existing hop if hopNo is provided
				this.Hops[hopNo] = hopData;
			} else {
				// Add the new hop to the list of hops
				this.Hops.push(hopData);
			}

			if (typeof map === "undefined" || !map || typeof BMapGL === "undefined") {
				return;
			}

			bindMapClickHandler(this);

			// 重新计算中心点并画图
			map.clearOverlays(); //清除覆盖物
			const visibleHops = collectVisibleHops(this.Hops);
			this.visibleHopIndexes = {};

			const pointlygon_array = []; //折线需要的数组
			const markerGroups = [];
			const groupByKey = {};
			let lastPathKey = null;

			for (let i = 0; i < visibleHops.length; i++) {
				const entry = visibleHops[i];
				this.visibleHopIndexes[entry.hopIndex] = true;

				const key = getCoordKey(entry.coords.lat, entry.coords.lng);
				if (key !== lastPathKey) {
					pointlygon_array.push(new BMapGL.Point(entry.coords.lng, entry.coords.lat));
					lastPathKey = key;
				}

				if (!groupByKey[key]) {
					const group = { coords: entry.coords, entries: [] };
					groupByKey[key] = group;
					markerGroups.push(group);
				}
				groupByKey[key].entries.push(entry);
			}

			for (let i = 0; i < markerGroups.length; i++) {
				const group = markerGroups[i];
				try {
					const point = new BMapGL.Point(group.coords.lng, group.coords.lat);
					const marker = new BMapGL.Marker(point); //创建标注点
					map.addOverlay(marker); //添加覆盖物
					const latestHop = group.entries[group.entries.length - 1].hop;
					marker.setTitle(formatHopRanges(group.entries) + "：" + formatText(latestHop.Geolocation).trim());

					marker.addEventListener("click", (e) => {
						if (e && e.domEvent && typeof e.domEvent.stopPropagation === "function") {
							e.domEvent.stopPropagation();
						}
						this._suppressNextMapClick = true;
						setTimeout(() => {
							this._suppressNextMapClick = false;
						}, 0);
						this.showGroupPopup(group.entries, group.entries.length - 1, true);
					});

					marker.addEventListener("mouseover", () => {
						if (!this.popupPinned) {
							this.showGroupPopup(group.entries, group.entries.length - 1, false);
						}
					});
				} catch (e) {}
			}

			reconcileActivePopup(this, markerGroups);

			if (pointlygon_array.length === 1) {
				map.centerAndZoom(pointlygon_array[0], 8);
				return;
			}
			if (pointlygon_array.length < 2) return;

			const polygon = new BMapGL.Polyline(pointlygon_array, { strokeColor: "red", strokeWeight: 2, strokeOpacity: 0.5 }); //创建折线
			//Polyline（坐标值，{线段颜色，线段宽度，线段透明度}）；
			map.addOverlay(polygon); //添加覆盖物
			map.setViewport(pointlygon_array); //设置地图的中心点和缩放级别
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
			const hop = this.Hops[hopNo];
			if (hop == null) return;

			const coords = parseCoordinates(hop);
			if (!coords) return;

			this.showPopup(hopNo);

			if (!this.visibleHopIndexes[hopNo]) return;
			if (typeof map === "undefined" || !map || typeof BMapGL === "undefined") return;

			const point = new BMapGL.Point(coords.lng, coords.lat);
			map.centerAndZoom(point, 8);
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

			// 创建左上角的悬浮提示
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
