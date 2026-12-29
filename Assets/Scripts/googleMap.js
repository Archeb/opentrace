(function () {
	const previousOpentrace = window.opentrace;
	if (previousOpentrace) {
		previousOpentrace.disposed = true;
		if (previousOpentrace.initPollTimer) {
			clearTimeout(previousOpentrace.initPollTimer);
			previousOpentrace.initPollTimer = null;
		}
		if (
			previousOpentrace.mapClickListener &&
			window.google &&
			window.google.maps &&
			window.google.maps.event &&
			typeof window.google.maps.event.removeListener === "function"
		) {
			window.google.maps.event.removeListener(previousOpentrace.mapClickListener);
		}
	}

	const existingMarkers = previousOpentrace && Array.isArray(previousOpentrace.markers)
		? previousOpentrace.markers
		: [];
	const existingPolyline = previousOpentrace && previousOpentrace.polyline
		? previousOpentrace.polyline
		: null;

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

	function clearOverlays(state) {
		const hasEventApi = Boolean(
			window.google &&
			window.google.maps &&
			window.google.maps.event &&
			typeof window.google.maps.event.clearInstanceListeners === "function"
		);

		if (state.markers) {
			state.markers.forEach(marker => {
				if (marker) {
					if (hasEventApi) {
						window.google.maps.event.clearInstanceListeners(marker);
					}
					if (typeof marker.setMap === "function") {
						marker.setMap(null);
					}
				}
			});
		}
		state.markers = [];

		if (state.polyline) {
			if (typeof state.polyline.setMap === "function") {
				state.polyline.setMap(null);
			}
			state.polyline = null;
		}
	}

	function clearOverlayMapTypes() {
		if (
			window.gmap &&
			window.gmap.overlayMapTypes &&
			typeof window.gmap.overlayMapTypes.clear === "function"
		) {
			window.gmap.overlayMapTypes.clear();
		}
	}

	function getMapStyles(darkMode) {
		if (!darkMode) {
			return [];
		}

		return [
			{
				"featureType": "all",
				"elementType": "labels.text.fill",
				"stylers": [
					{
						"saturation": 36
					},
					{
						"color": "#000000"
					},
					{
						"lightness": 40
					}
				]
			},
			{
				"featureType": "all",
				"elementType": "labels.text.stroke",
				"stylers": [
					{
						"visibility": "on"
					},
					{
						"color": "#000000"
					},
					{
						"lightness": 16
					}
				]
			},
			{
				"featureType": "all",
				"elementType": "labels.icon",
				"stylers": [
					{
						"visibility": "off"
					}
				]
			},
			{
				"featureType": "administrative",
				"elementType": "geometry.fill",
				"stylers": [
					{
						"color": "#000000"
					},
					{
						"lightness": 20
					}
				]
			},
			{
				"featureType": "administrative",
				"elementType": "geometry.stroke",
				"stylers": [
					{
						"color": "#000000"
					},
					{
						"lightness": 17
					},
					{
						"weight": 1.2
					}
				]
			},
			{
				"featureType": "landscape",
				"elementType": "geometry",
				"stylers": [
					{
						"color": "#000000"
					},
					{
						"lightness": 20
					}
				]
			},
			{
				"featureType": "poi",
				"elementType": "geometry",
				"stylers": [
					{
						"color": "#000000"
					},
					{
						"lightness": 21
					}
				]
			},
			{
				"featureType": "road.highway",
				"elementType": "geometry.fill",
				"stylers": [
					{
						"color": "#000000"
					},
					{
						"lightness": 17
					}
				]
			},
			{
				"featureType": "road.highway",
				"elementType": "geometry.stroke",
				"stylers": [
					{
						"color": "#000000"
					},
					{
						"lightness": 29
					},
					{
						"weight": 0.2
					}
				]
			},
			{
				"featureType": "road.arterial",
				"elementType": "geometry",
				"stylers": [
					{
						"color": "#000000"
					},
					{
						"lightness": 18
					}
				]
			},
			{
				"featureType": "road.local",
				"elementType": "geometry",
				"stylers": [
					{
						"color": "#000000"
					},
					{
						"lightness": 16
					}
				]
			},
			{
				"featureType": "transit",
				"elementType": "geometry",
				"stylers": [
					{
						"color": "#000000"
					},
					{
						"lightness": 19
					}
				]
			},
			{
				"featureType": "water",
				"elementType": "geometry",
				"stylers": [
					{
						"color": "#000000"
					},
					{
						"lightness": 17
					}
				]
			}
		];
	}

	function isGoogleMapsReady() {
		return Boolean(
			window.google &&
			window.google.maps &&
			typeof window.google.maps.Map === "function"
		);
	}

	function isUsableMapInstance(mapDiv) {
		if (!window.gmap || !mapDiv) return false;
		if (typeof window.gmap.getDiv === "function" && window.gmap.getDiv() !== mapDiv) {
			return false;
		}
		if (window.gmap.__opentraceRootChild && !mapDiv.contains(window.gmap.__opentraceRootChild)) {
			return false;
		}
		return true;
	}

	function bindMapClickHandler(state) {
		if (
			!window.gmap ||
			state.mapClickListener ||
			!window.google ||
			!window.google.maps ||
			!window.google.maps.event ||
			typeof window.google.maps.event.addListener !== "function"
		) {
			return;
		}

		state.mapClickListener = window.google.maps.event.addListener(window.gmap, "click", () => {
			if (state._suppressNextMapClick) return;
			if (state.popupPinned) {
				closePopup(state);
			}
		});
	}

	function ensureMapInstance(state, resetView, applyStyles) {
		if (!isGoogleMapsReady()) return { ok: false, recreated: false };

		const mapDiv = document.getElementById("map");
		if (!mapDiv) return { ok: false, recreated: false };

		const styles = getMapStyles(state.darkMode);
		let recreated = false;

		if (isUsableMapInstance(mapDiv)) {
			if (applyStyles || window.gmap.__opentraceDarkMode !== state.darkMode) {
				if (typeof window.gmap.setOptions === "function") {
					window.gmap.setOptions({ styles: styles });
				}
				window.gmap.__opentraceDarkMode = state.darkMode;
			}
			if (resetView) {
				if (typeof window.gmap.setCenter === "function") {
					window.gmap.setCenter({ lat: 0, lng: 0 });
				}
				if (typeof window.gmap.setZoom === "function") {
					window.gmap.setZoom(2);
				}
			}
			if (!window.gmap.__opentraceRootChild && mapDiv.firstElementChild) {
				window.gmap.__opentraceRootChild = mapDiv.firstElementChild;
			}
		} else {
			if (
				state.mapClickListener &&
				window.google &&
				window.google.maps &&
				window.google.maps.event &&
				typeof window.google.maps.event.removeListener === "function"
			) {
				window.google.maps.event.removeListener(state.mapClickListener);
			}
			state.mapClickListener = null;

			window.gmap = new google.maps.Map(mapDiv, {
				center: { lat: 0, lng: 0 },
				styles: styles,
				zoom: 2,
				disableDefaultUI: true
			});
			window.gmap.__opentraceRootChild = mapDiv.firstElementChild || null;
			window.gmap.__opentraceDarkMode = state.darkMode;
			recreated = true;
		}

		bindMapClickHandler(state);
		return { ok: true, recreated: recreated };
	}

	function delay(ms, state) {
		return new Promise((resolve) => {
			state.initPollTimer = setTimeout(() => {
				state.initPollTimer = null;
				resolve();
			}, ms);
		});
	}

	function yieldAfterHostInit(state) {
		return new Promise((resolve) => {
			Promise.resolve().then(() => {
				if (state.disposed) {
					resolve();
					return;
				}
				const finish = () => {
					if (state.disposed) {
						resolve();
						return;
					}
					state.initPollTimer = setTimeout(() => {
						state.initPollTimer = null;
						resolve();
					}, 0);
				};
				if (typeof requestAnimationFrame === "function") {
					requestAnimationFrame(finish);
				} else {
					finish();
				}
			});
		});
	}

	function getMarkerConstructor(state) {
		if (window.google && window.google.maps && typeof window.google.maps.Marker === "function") {
			return window.google.maps.Marker;
		}
		if (state && typeof state.markerCtor === "function") {
			return state.markerCtor;
		}
		return null;
	}

	function needsMarkerLibrary(state) {
		return (
			!getMarkerConstructor(state) &&
			Boolean(window.google && window.google.maps && typeof window.google.maps.importLibrary === "function") &&
			!(state && state.markerImportAttempted)
		);
	}

	async function ensureMarkerLibrary(state) {
		if (getMarkerConstructor(state) || (state && state.markerImportAttempted)) {
			return;
		}
		if (state) {
			state.markerImportAttempted = true;
		}
		if (!window.google || !window.google.maps || typeof window.google.maps.importLibrary !== "function") {
			return;
		}
		try {
			const markerLib = await window.google.maps.importLibrary("marker");
			if (state && !state.disposed && markerLib && typeof markerLib.Marker === "function") {
				state.markerCtor = markerLib.Marker;
			}
		} catch (err) {
			console.error("Failed to import Google Maps marker library:", err);
		}
	}

	async function waitForGoogleMaps(state) {
		const maxAttempts = 200;
		for (let attempt = 0; attempt < maxAttempts; attempt++) {
			if (state.disposed) return false;

			const mapDiv = document.getElementById("map");
			if (mapDiv && isGoogleMapsReady()) {
				await ensureMarkerLibrary(state);
				if (state.disposed) return false;
				return true;
			}

			if (
				mapDiv &&
				window.google &&
				window.google.maps &&
				typeof window.google.maps.importLibrary === "function"
			) {
				try {
					await window.google.maps.importLibrary("maps");
					if (state.disposed) return false;
				} catch (err) {
					console.error("Failed to import Google Maps library:", err);
					return false;
				}

				await ensureMarkerLibrary(state);
				if (state.disposed) return false;

				// Yield one microtask and frame so the host sample page's own
				// `new Map(...)` finishes before we initialize window.gmap on #map.
				await yieldAfterHostInit(state);
				if (state.disposed) return false;

				if (isGoogleMapsReady()) {
					return true;
				}
			}

			await delay(50, state);
		}

		return Boolean(document.getElementById("map") && isGoogleMapsReady());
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
		markers: existingMarkers,
		polyline: existingPolyline,
		hideMapPopup: false,
		darkMode: false,
		pendingDarkMode: false,
		pendingFocusHopNo: null,
		ready: false,
		initPromise: null,
		initPollTimer: null,
		disposed: false,
		popupPinned: false,
		activePopupIsGroup: false,
		activePopupHopIndex: null,
		activePopupTimeCell: null,
		mapClickListener: null,
		_suppressNextMapClick: false,
		markerImportAttempted: false,
		markerCtor: null,

		ensureMapReady: function () {
			if (this.initPromise) {
				return this.initPromise;
			}

			const promise = waitForGoogleMaps(this).then((loaded) => {
				if (this.initPromise === promise) {
					this.initPromise = null;
				}
				if (this.disposed || !loaded) {
					return false;
				}

				this.darkMode = Boolean(this.pendingDarkMode);
				if (!ensureMapInstance(this, true, true).ok) {
					return false;
				}

				clearOverlayMapTypes();
				this.ready = true;

				if (this.Hops.length > 0) {
					this.redraw();
				}

				if (this.pendingFocusHopNo !== null) {
					const focusHopNo = this.pendingFocusHopNo;
					this.pendingFocusHopNo = null;
					const focusHop = this.Hops[focusHopNo];
					const focusCoords = parseCoordinates(focusHop);
					if (
						focusCoords &&
						this.visibleHopIndexes[focusHopNo] &&
						window.gmap &&
						typeof window.gmap.setCenter === "function"
					) {
						const hopPos = typeof window.google.maps.LatLng === "function"
							? new google.maps.LatLng(focusCoords.lat, focusCoords.lng)
							: { lat: focusCoords.lat, lng: focusCoords.lng };
						window.gmap.setCenter(hopPos);
					}
				}

				return true;
			}).catch((err) => {
				if (this.initPromise === promise) {
					this.initPromise = null;
				}
				console.error("Google Maps async initialization failed:", err);
				return false;
			});

			this.initPromise = promise;
			return promise;
		},

		redraw: function () {
			if (!isGoogleMapsReady()) return;
			if (!ensureMapInstance(this, false, false).ok) return;

			// Remove the previous marker/listener graph before redrawing. Merely
			// clearing overlayMapTypes does not detach Marker instances.
			clearOverlays(this);

			const visibleHops = collectVisibleHops(this.Hops);
			this.visibleHopIndexes = {};

			const hasLatLng = typeof window.google.maps.LatLng === "function";
			const MarkerCtor = getMarkerConstructor(this);
			const hasMarker = typeof MarkerCtor === "function";
			const hasPolyline = typeof window.google.maps.Polyline === "function";
			const hasBounds = typeof window.google.maps.LatLngBounds === "function";
			const hasEvent = Boolean(
				window.google.maps.event &&
				typeof window.google.maps.event.addListener === "function"
			);

			const path = [];
			const markerGroups = [];
			const groupByKey = {};
			let lastPathKey = null;

			for (let i = 0; i < visibleHops.length; i++) {
				const entry = visibleHops[i];
				this.visibleHopIndexes[entry.hopIndex] = true;

				const key = getCoordKey(entry.coords.lat, entry.coords.lng);
				if (key !== lastPathKey) {
					const point = hasLatLng
						? new google.maps.LatLng(entry.coords.lat, entry.coords.lng)
						: { lat: entry.coords.lat, lng: entry.coords.lng };
					path.push(point);
					lastPathKey = key;
				}

				if (!groupByKey[key]) {
					const group = { coords: entry.coords, entries: [] };
					groupByKey[key] = group;
					markerGroups.push(group);
				}
				groupByKey[key].entries.push(entry);
			}

			if (hasMarker && window.gmap) {
				for (let i = 0; i < markerGroups.length; i++) {
					const group = markerGroups[i];
					const latLng = hasLatLng
						? new google.maps.LatLng(group.coords.lat, group.coords.lng)
						: { lat: group.coords.lat, lng: group.coords.lng };
					const latestHop = group.entries[group.entries.length - 1].hop;
					const marker = new MarkerCtor({
						position: latLng,
						map: window.gmap,
						title: formatHopRanges(group.entries) + ": " + formatText(latestHop.Geolocation).trim()
					});
					this.markers.push(marker);

					if (hasEvent) {
						google.maps.event.addListener(marker, "click", () => {
							this._suppressNextMapClick = true;
							setTimeout(() => {
								this._suppressNextMapClick = false;
							}, 0);
							this.showGroupPopup(group.entries, group.entries.length - 1, true);
						});

						google.maps.event.addListener(marker, "mouseover", () => {
							if (!this.popupPinned) {
								this.showGroupPopup(group.entries, group.entries.length - 1, false);
							}
						});
					}
				}
			}

			// Connect the markers with a polyline
			if (path.length > 0 && hasPolyline && window.gmap) {
				const polyline = new google.maps.Polyline({
					path: path,
					strokeColor: "#FF0000",
					strokeOpacity: 1.0,
					strokeWeight: 2,
					clickable: false
				});
				polyline.setMap(window.gmap);
				this.polyline = polyline;
			}

			if (path.length > 1 && hasBounds && window.gmap && typeof window.gmap.fitBounds === "function") {
				// Get the bounds of the path
				const bounds = new google.maps.LatLngBounds();
				for (let i = 0; i < path.length; i++) {
					bounds.extend(path[i]);
				}
				// Fit the map to those bounds
				window.gmap.fitBounds(bounds);
			} else if (path.length === 1 && window.gmap) {
				if (typeof window.gmap.setCenter === "function") {
					window.gmap.setCenter(path[0]);
				}
				if (typeof window.gmap.setZoom === "function") {
					window.gmap.setZoom(8);
				}
			}

			reconcileActivePopup(this, markerGroups);
		},

		reset: function (hideMapPopup = false, darkMode = false) {
			clearOverlays(this);

			this.Hops = [];
			this.visibleHopIndexes = {};
			this.hideMapPopup = hideMapPopup;
			this.darkMode = Boolean(darkMode);
			this.pendingDarkMode = this.darkMode;
			this.pendingFocusHopNo = null;
			closePopup(this);

			if (!this.initPromise && !needsMarkerLibrary(this) && ensureMapInstance(this, true, true).ok) {
				clearOverlayMapTypes();
				this.ready = true;
				return;
			}

			this.ready = false;
			this.ensureMapReady();
		},

		updateHop: function (hop, hopNo = undefined) {
			// Parse the JSON string into an object
			const hopData = JSON.parse(hop);
			console.log(hopData);

			if (hopNo !== undefined) {
				// Update the existing hop if hopNo is provided
				this.Hops[hopNo] = hopData;
			} else {
				// Add the new hop to the list of hops
				this.Hops.push(hopData);
			}

			if (this.initPromise || !isGoogleMapsReady() || needsMarkerLibrary(this) || !document.getElementById("map")) {
				const visibleHops = collectVisibleHops(this.Hops);
				this.visibleHopIndexes = {};
				for (let i = 0; i < visibleHops.length; i++) {
					this.visibleHopIndexes[visibleHops[i].hopIndex] = true;
				}
				this.ready = false;
				this.ensureMapReady();
				return;
			}

			this.ready = true;
			this.redraw();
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

			if (this.initPromise || !isGoogleMapsReady() || needsMarkerLibrary(this)) {
				this.pendingFocusHopNo = hopNo;
				this.ready = false;
				this.ensureMapReady();
				return;
			}

			const mapStatus = ensureMapInstance(this, false, false);
			if (!mapStatus.ok) {
				this.pendingFocusHopNo = hopNo;
				this.ready = false;
				this.ensureMapReady();
				return;
			}

			if (mapStatus.recreated && this.Hops.length > 0) {
				this.redraw();
			}

			this.pendingFocusHopNo = null;
			if (!this.visibleHopIndexes[hopNo]) return;

			if (window.gmap && typeof window.gmap.setCenter === "function") {
				const hopPos = typeof window.google.maps.LatLng === "function"
					? new google.maps.LatLng(coords.lat, coords.lng)
					: { lat: coords.lat, lng: coords.lng };
				window.gmap.setCenter(hopPos);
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
